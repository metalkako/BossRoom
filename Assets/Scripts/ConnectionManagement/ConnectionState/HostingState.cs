using System;
using System.Collections;
using System.Collections.Generic;
using Unity.BossRoom.Infrastructure;
using Unity.BossRoom.UnityServices.Sessions;
using Unity.Collections;
using Unity.Multiplayer.Samples.BossRoom;
using Unity.Multiplayer.Samples.Utilities;
using Unity.Netcode;
using UnityEngine;
using VContainer;

namespace Unity.BossRoom.ConnectionManagement
{
    /// <summary>
    /// Connection state corresponding to a listening host. Handles incoming client connections. When shutting down or
    /// being timed out, transitions to the Offline state.
    /// </summary>
    class HostingState : OnlineState
    {
        [Inject]
        MultiplayerServicesFacade m_MultiplayerServicesFacade;
        [Inject]
        IPublisher<ConnectionEventMessage> m_ConnectionEventPublisher;
        [Inject]
        IPublisher<ReconnectMessage> m_ReconnectMessagePublisher;

        // used in ApprovalCheck. This is intended as a bit of light protection against DOS attacks that rely on sending silly big buffers of garbage.
        const int k_MaxConnectPayload = 1024;

        readonly HashSet<ulong> m_VoluntaryLeaveClientIds = new HashSet<ulong>();
        readonly Dictionary<string, Coroutine> m_ReconnectWaitCoroutines = new Dictionary<string, Coroutine>();
        bool m_EndingMatch;
        bool m_LeaveHandlerRegistered;

        public override void Enter()
        {
            m_EndingMatch = false;
            m_VoluntaryLeaveClientIds.Clear();
            m_ReconnectWaitCoroutines.Clear();
            m_ConnectionManager.SetMatchPaused(false);

            //The "BossRoom" server always advances to CharSelect immediately on start. Different games
            //may do this differently.
            SceneLoaderWrapper.Instance.LoadScene("CharSelect", useNetworkSceneManager: true);

            if (m_MultiplayerServicesFacade.CurrentUnitySession != null)
            {
                m_MultiplayerServicesFacade.BeginTracking();
            }

            RegisterVoluntaryLeaveHandler();
        }

        public override void Exit()
        {
            UnregisterVoluntaryLeaveHandler();
            CancelAllReconnectWaits();
            m_VoluntaryLeaveClientIds.Clear();
            m_ConnectionManager.SetMatchPaused(false);
            SessionManager<SessionPlayerData>.Instance.OnServerEnded();
        }

        public override void OnClientConnected(ulong clientId)
        {
            var playerData = SessionManager<SessionPlayerData>.Instance.GetPlayerData(clientId);
            if (playerData != null)
            {
                m_ConnectionEventPublisher.Publish(new ConnectionEventMessage() { ConnectStatus = ConnectStatus.Success, PlayerName = playerData.Value.PlayerName });
            }
            else
            {
                // This should not happen since player data is assigned during connection approval
                Debug.LogError($"No player data associated with client {clientId}");
                var reason = JsonUtility.ToJson(ConnectStatus.GenericDisconnect);
                m_ConnectionManager.NetworkManager.DisconnectClient(clientId, reason);
                return;
            }

            var playerId = SessionManager<SessionPlayerData>.Instance.GetPlayerId(clientId);
            if (!string.IsNullOrEmpty(playerId) && m_ReconnectWaitCoroutines.ContainsKey(playerId))
            {
                CancelReconnectWait(playerId);
                if (m_ReconnectWaitCoroutines.Count == 0)
                {
                    ResumeMatch();
                }
                else
                {
                    m_ConnectionManager.StartCoroutine(SendPauseStateNextFrame(clientId));
                }
            }
            else if (m_ConnectionManager.IsMatchPaused)
            {
                m_ConnectionManager.StartCoroutine(SendPauseStateNextFrame(clientId));
            }
        }

        IEnumerator SendPauseStateNextFrame(ulong clientId)
        {
            // Wait until the reconnecting client has entered ClientConnected and registered pause handlers.
            yield return null;
            if (!m_EndingMatch && m_ConnectionManager.IsMatchPaused &&
                m_ConnectionManager.NetworkManager.ConnectedClients.ContainsKey(clientId))
            {
                SendPauseStateToClient(clientId, paused: true);
            }
        }

        public override void OnClientDisconnect(ulong clientId)
        {
            if (m_EndingMatch)
            {
                return;
            }

            if (clientId == m_ConnectionManager.NetworkManager.LocalClientId)
            {
                return;
            }

            var playerId = SessionManager<SessionPlayerData>.Instance.GetPlayerId(clientId);
            var voluntaryLeave = m_VoluntaryLeaveClientIds.Remove(clientId);
            SessionPlayerData? sessionData = null;
            if (playerId != null)
            {
                sessionData = SessionManager<SessionPlayerData>.Instance.GetPlayerData(playerId);
                if (sessionData.HasValue && voluntaryLeave)
                {
                    m_ConnectionEventPublisher.Publish(new ConnectionEventMessage() { ConnectStatus = ConnectStatus.GenericDisconnect, PlayerName = sessionData.Value.PlayerName });
                }
            }

            SessionManager<SessionPlayerData>.Instance.DisconnectClient(clientId);

            if (voluntaryLeave)
            {
                EndMatchAndReturnToMenu(ConnectStatus.HostEndedSession);
                return;
            }

            // Connection drop: pause the match and wait for this player to reconnect.
            if (!string.IsNullOrEmpty(playerId))
            {
                BeginReconnectWait(playerId);
            }
            else
            {
                EndMatchAndReturnToMenu(ConnectStatus.GenericDisconnect);
            }
        }

        public override void OnUserRequestedShutdown()
        {
            EndMatchAndReturnToMenu(ConnectStatus.HostEndedSession);
        }

        public override void OnServerStopped()
        {
            m_ConnectStatusPublisher.Publish(ConnectStatus.GenericDisconnect);
            m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
        }

        public override void OnTransportFailure()
        {
            EndMatchAndReturnToMenu(ConnectStatus.GenericDisconnect);
        }

        /// <summary>
        /// This logic plugs into the "ConnectionApprovalResponse" exposed by Netcode.NetworkManager. It is run every time a client connects to us.
        /// The complementary logic that runs when the client starts its connection can be found in ClientConnectingState.
        /// </summary>
        /// <remarks>
        /// Multiple things can be done here, some asynchronously. For example, it could authenticate your user against an auth service like UGS' auth service. It can
        /// also send custom messages to connecting users before they receive their connection result (this is useful to set status messages client side
        /// when connection is refused, for example).
        /// Note on authentication: It's usually harder to justify having authentication in a client hosted game's connection approval. Since the host can't be trusted,
        /// clients shouldn't send it private authentication tokens you'd usually send to a dedicated server.
        /// </remarks>
        /// <param name="request"> The initial request contains, among other things, binary data passed into StartClient. In our case, this is the client's GUID,
        /// which is a unique identifier for their install of the game that persists across app restarts.
        ///  <param name="response"> Our response to the approval process. In case of connection refusal with custom return message, we delay using the Pending field.
        public override void ApprovalCheck(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            var connectionData = request.Payload;
            var clientId = request.ClientNetworkId;
            if (connectionData.Length > k_MaxConnectPayload)
            {
                // If connectionData too high, deny immediately to avoid wasting time on the server. This is intended as
                // a bit of light protection against DOS attacks that rely on sending silly big buffers of garbage.
                response.Approved = false;
                return;
            }

            var payload = System.Text.Encoding.UTF8.GetString(connectionData);
            var connectionPayload = JsonUtility.FromJson<ConnectionPayload>(payload); // https://docs.unity3d.com/2020.2/Documentation/Manual/JSONSerialization.html
            var gameReturnStatus = GetConnectStatus(connectionPayload);

            if (gameReturnStatus == ConnectStatus.Success)
            {
                SessionManager<SessionPlayerData>.Instance.SetupConnectingPlayerSessionData(clientId, connectionPayload.playerId,
                    new SessionPlayerData(clientId, connectionPayload.playerName, new NetworkGuid(), 0, true));

                // connection approval will create a player object for you
                response.Approved = true;
                response.CreatePlayerObject = true;
                response.Position = Vector3.zero;
                response.Rotation = Quaternion.identity;
                return;
            }

            response.Approved = false;
            response.Reason = JsonUtility.ToJson(gameReturnStatus);
            if (m_MultiplayerServicesFacade.CurrentUnitySession != null)
            {
                m_MultiplayerServicesFacade.RemovePlayerFromSessionAsync(connectionPayload.playerId);
            }
        }

        ConnectStatus GetConnectStatus(ConnectionPayload connectionPayload)
        {
            var isReconnect = IsDisconnectedSessionPlayer(connectionPayload.playerId);

            if (m_ConnectionManager.IsLobbyLocked && !isReconnect)
            {
                return ConnectStatus.ServerFull;
            }

            if (!isReconnect && m_ConnectionManager.NetworkManager.ConnectedClientsIds.Count >= m_ConnectionManager.MaxConnectedPlayers)
            {
                return ConnectStatus.ServerFull;
            }

            // Editor and development players report Debug.isDebugBuild, while a
            // release phone APK does not. Mixed Mac/phone tests must still join.
            return SessionManager<SessionPlayerData>.Instance.IsDuplicateConnection(connectionPayload.playerId) ?
                ConnectStatus.LoggedInAgain : ConnectStatus.Success;
        }

        static bool IsDisconnectedSessionPlayer(string playerId)
        {
            if (string.IsNullOrEmpty(playerId))
            {
                return false;
            }

            var playerData = SessionManager<SessionPlayerData>.Instance.GetPlayerData(playerId);
            return playerData != null && !playerData.Value.IsConnected;
        }

        void BeginReconnectWait(string playerId)
        {
            if (m_ReconnectWaitCoroutines.ContainsKey(playerId))
            {
                return;
            }

            PauseMatch();
            m_ReconnectWaitCoroutines[playerId] = m_ConnectionManager.StartCoroutine(ReconnectTimeoutCoroutine(playerId));
        }

        IEnumerator ReconnectTimeoutCoroutine(string playerId)
        {
            yield return new WaitForSecondsRealtime(ConnectionManager.k_ReconnectWaitSeconds);

            m_ReconnectWaitCoroutines.Remove(playerId);
            if (!m_EndingMatch)
            {
                EndMatchAndReturnToMenu(ConnectStatus.GenericDisconnect);
            }
        }

        void CancelReconnectWait(string playerId)
        {
            if (m_ReconnectWaitCoroutines.TryGetValue(playerId, out var coroutine))
            {
                if (coroutine != null)
                {
                    m_ConnectionManager.StopCoroutine(coroutine);
                }

                m_ReconnectWaitCoroutines.Remove(playerId);
            }
        }

        void CancelAllReconnectWaits()
        {
            foreach (var coroutine in m_ReconnectWaitCoroutines.Values)
            {
                if (coroutine != null)
                {
                    m_ConnectionManager.StopCoroutine(coroutine);
                }
            }

            m_ReconnectWaitCoroutines.Clear();
        }

        void PauseMatch()
        {
            m_ConnectionManager.SetMatchPaused(true);
            m_ConnectStatusPublisher.Publish(ConnectStatus.Reconnecting);
            m_ReconnectMessagePublisher.Publish(new ReconnectMessage(0, 1));
            BroadcastPauseState(paused: true);
        }

        void ResumeMatch()
        {
            m_ConnectionManager.SetMatchPaused(false);
            m_ReconnectMessagePublisher.Publish(new ReconnectMessage(1, 1));
            BroadcastPauseState(paused: false);
        }

        void BroadcastPauseState(bool paused)
        {
            var messaging = m_ConnectionManager.NetworkManager.CustomMessagingManager;
            if (messaging == null)
            {
                return;
            }

            var messageName = paused ? ConnectionManager.k_MatchPausedMessage : ConnectionManager.k_MatchResumedMessage;
            using var writer = new FastBufferWriter(0, Allocator.Temp);
            messaging.SendNamedMessageToAll(messageName, writer);
        }

        void SendPauseStateToClient(ulong clientId, bool paused)
        {
            var messaging = m_ConnectionManager.NetworkManager.CustomMessagingManager;
            if (messaging == null)
            {
                return;
            }

            var messageName = paused ? ConnectionManager.k_MatchPausedMessage : ConnectionManager.k_MatchResumedMessage;
            using var writer = new FastBufferWriter(0, Allocator.Temp);
            messaging.SendNamedMessage(messageName, clientId, writer);
        }

        void EndMatchAndReturnToMenu(ConnectStatus clientReason)
        {
            if (m_EndingMatch)
            {
                return;
            }

            m_EndingMatch = true;
            CancelAllReconnectWaits();
            m_ConnectionManager.SetMatchPaused(false);

            var reason = JsonUtility.ToJson(clientReason);
            var networkManager = m_ConnectionManager.NetworkManager;
            for (var i = networkManager.ConnectedClientsIds.Count - 1; i >= 0; i--)
            {
                var id = networkManager.ConnectedClientsIds[i];
                if (id != networkManager.LocalClientId)
                {
                    networkManager.DisconnectClient(id, reason);
                }
            }

            m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
        }

        void RegisterVoluntaryLeaveHandler()
        {
            var messaging = m_ConnectionManager.NetworkManager.CustomMessagingManager;
            if (messaging == null || m_LeaveHandlerRegistered)
            {
                return;
            }

            messaging.RegisterNamedMessageHandler(ConnectionManager.k_VoluntaryLeaveMessage, OnVoluntaryLeaveMessage);
            m_LeaveHandlerRegistered = true;
        }

        void UnregisterVoluntaryLeaveHandler()
        {
            var messaging = m_ConnectionManager.NetworkManager != null
                ? m_ConnectionManager.NetworkManager.CustomMessagingManager
                : null;
            if (messaging == null || !m_LeaveHandlerRegistered)
            {
                m_LeaveHandlerRegistered = false;
                return;
            }

            messaging.UnregisterNamedMessageHandler(ConnectionManager.k_VoluntaryLeaveMessage);
            m_LeaveHandlerRegistered = false;
        }

        void OnVoluntaryLeaveMessage(ulong senderClientId, FastBufferReader _)
        {
            m_VoluntaryLeaveClientIds.Add(senderClientId);
            if (!m_EndingMatch)
            {
                EndMatchAndReturnToMenu(ConnectStatus.HostEndedSession);
            }
        }
    }
}
