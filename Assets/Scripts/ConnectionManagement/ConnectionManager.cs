using System;
using System.Collections.Generic;
using Unity.BossRoom.UnityServices.Sessions;
using Unity.BossRoom.Utils;
using Unity.Netcode;
using UnityEngine;
using UUnity.BossRoom.ConnectionManagement;
using VContainer;

namespace Unity.BossRoom.ConnectionManagement
{
    public enum ConnectStatus
    {
        Undefined,
        Success,                  //client successfully connected. This may also be a successful reconnect.
        ServerFull,               //can't join, server is already at capacity.
        LoggedInAgain,            //logged in on a separate client, causing this one to be kicked out.
        UserRequestedDisconnect,  //Intentional Disconnect triggered by the user.
        GenericDisconnect,        //server disconnected, but no specific reason given.
        Reconnecting,             //client lost connection and is attempting to reconnect.
        IncompatibleBuildType,    //client build type is incompatible with server.
        HostEndedSession,         //host intentionally ended the session.
        StartHostFailed,          // server failed to bind
        StartClientFailed         // failed to connect to server and/or invalid network endpoint
    }

    public struct ReconnectMessage
    {
        public int CurrentAttempt;
        public int MaxAttempt;

        public ReconnectMessage(int currentAttempt, int maxAttempt)
        {
            CurrentAttempt = currentAttempt;
            MaxAttempt = maxAttempt;
        }
    }

    public struct ConnectionEventMessage : INetworkSerializeByMemcpy
    {
        public ConnectStatus ConnectStatus;
        public FixedPlayerName PlayerName;
    }

    [Serializable]
    public class ConnectionPayload
    {
        public string playerId;
        public string playerName;
        public bool isDebug;
    }

    /// <summary>
    /// This state machine handles connection through the NetworkManager. It is responsible for listening to
    /// NetworkManger callbacks and other outside calls and redirecting them to the current ConnectionState object.
    /// </summary>
    public class ConnectionManager : MonoBehaviour
    {
        ConnectionState m_CurrentState;

        [Inject]
        NetworkManager m_NetworkManager;
        public NetworkManager NetworkManager => m_NetworkManager;

        [SerializeField]
        int m_NbReconnectAttempts = 2;

        public int NbReconnectAttempts => m_NbReconnectAttempts;

        [Inject]
        IObjectResolver m_Resolver;
        [Inject]
        MultiplayerServicesFacade m_MultiplayerServicesFacade;
        [Inject]
        ProfileManager m_ProfileManager;

        public const int k_MaxPlayers = 4;

        /// <summary>
        /// How long the host waits for a dropped client to reconnect before ending the match.
        /// </summary>
        public const float k_ReconnectWaitSeconds = 30f;

        internal const string k_VoluntaryLeaveMessage = "BossRoomVoluntaryLeave";
        internal const string k_MatchPausedMessage = "BossRoomMatchPaused";
        internal const string k_MatchResumedMessage = "BossRoomMatchResumed";

        public int MaxConnectedPlayers = k_MaxPlayers;

        /// <summary>
        /// True while the match is paused because a client lost connection.
        /// </summary>
        public bool IsMatchPaused { get; private set; }

        /// <summary>
        /// Pauses or resumes local gameplay. Uses time scale so combat, AI, and timers freeze together.
        /// </summary>
        public void SetMatchPaused(bool paused)
        {
            IsMatchPaused = paused;
            Time.timeScale = paused ? 0f : 1f;
        }

        /// <summary>
        /// When true, connection approval refuses new players so matchmaking cannot add anyone mid-game.
        /// </summary>
        public bool IsLobbyLocked { get; private set; }

        public void LockLobby()
        {
            IsLobbyLocked = true;
        }

        public void UnlockLobby()
        {
            IsLobbyLocked = false;
        }

        internal readonly OfflineState m_Offline = new OfflineState();
        internal readonly ClientConnectingState m_ClientConnecting = new ClientConnectingState();
        internal readonly ClientConnectedState m_ClientConnected = new ClientConnectedState();
        internal readonly ClientReconnectingState m_ClientReconnecting = new ClientReconnectingState();
        internal readonly StartingHostState m_StartingHost = new StartingHostState();
        internal readonly SessionConnectingState m_SessionConnecting = new SessionConnectingState();
        internal readonly HostingState m_Hosting = new HostingState();

        void Awake()
        {
            DontDestroyOnLoad(gameObject);
        }

        void Start()
        {
            List<ConnectionState> states = new() { m_Offline, m_ClientConnecting, m_ClientConnected, m_ClientReconnecting, m_StartingHost, m_SessionConnecting, m_Hosting };
            foreach (var connectionState in states)
            {
                m_Resolver.Inject(connectionState);
            }

            MaxConnectedPlayers = k_MaxPlayers;
            UnlockLobby();

            m_CurrentState = m_Offline;

            NetworkManager.OnConnectionEvent += OnConnectionEvent;
            NetworkManager.OnServerStarted += OnServerStarted;
            NetworkManager.ConnectionApprovalCallback += ApprovalCheck;
            NetworkManager.OnTransportFailure += OnTransportFailure;
            NetworkManager.OnServerStopped += OnServerStopped;
        }

        void OnDestroy()
        {
            NetworkManager.OnConnectionEvent -= OnConnectionEvent;
            NetworkManager.OnServerStarted -= OnServerStarted;
            NetworkManager.ConnectionApprovalCallback -= ApprovalCheck;
            NetworkManager.OnTransportFailure -= OnTransportFailure;
            NetworkManager.OnServerStopped -= OnServerStopped;
        }

        internal void ChangeState(ConnectionState nextState)
        {
            Debug.Log($"{name}: Changed connection state from {m_CurrentState.GetType().Name} to {nextState.GetType().Name}.");

            if (m_CurrentState != null)
            {
                m_CurrentState.Exit();
            }
            m_CurrentState = nextState;
            m_CurrentState.Enter();
        }

        void OnConnectionEvent(NetworkManager networkManager, ConnectionEventData connectionEventData)
        {
            switch (connectionEventData.EventType)
            {
                case ConnectionEvent.ClientConnected:
                    m_CurrentState.OnClientConnected(connectionEventData.ClientId);
                    break;
                case ConnectionEvent.ClientDisconnected:
                    m_CurrentState.OnClientDisconnect(connectionEventData.ClientId);
                    break;
            }
        }

        void OnServerStarted()
        {
            m_CurrentState.OnServerStarted();
        }

        void ApprovalCheck(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            m_CurrentState.ApprovalCheck(request, response);
        }

        void OnTransportFailure()
        {
            m_CurrentState.OnTransportFailure();
        }

        void OnServerStopped(bool _) // we don't need this parameter as the ConnectionState already carries the relevant information
        {
            m_CurrentState.OnServerStopped();
        }

        public void StartClientSession(string playerName)
        {
            m_CurrentState.StartClientSession(playerName);
        }

        public void StartClientIp(string playerName, string ipaddress, int port)
        {
            m_CurrentState.StartClientIP(playerName, ipaddress, port);
        }

        public void StartHostSession(string playerName)
        {
            m_CurrentState.StartHostSession(playerName);
        }

        public void StartHostIp(string playerName, string ipaddress, int port)
        {
            m_CurrentState.StartHostIP(playerName, ipaddress, port);
        }

        /// <summary>
        /// Enters a matchmaking connection state before Lobby/Relay starts NGO.
        /// </summary>
        public void BeginRelayMatchmaking(string playerName)
        {
            var connectionMethod = new ConnectionMethodRelay(m_MultiplayerServicesFacade, this, m_ProfileManager, playerName);
            m_ClientReconnecting.Configure(connectionMethod);
            ChangeState(m_SessionConnecting.Configure(connectionMethod));
        }

        /// <summary>
        /// Completes matchmaking if NGO already started before the session role was applied.
        /// </summary>
        public void CompleteRelayMatchmaking(bool isHost)
        {
            if (m_CurrentState != m_SessionConnecting)
            {
                return;
            }

            if (isHost && NetworkManager.IsServer)
            {
                m_CurrentState.OnServerStarted();
            }
            else if (!isHost && NetworkManager.IsConnectedClient)
            {
                m_CurrentState.OnClientConnected(NetworkManager.LocalClientId);
            }
        }

        public void RequestShutdown()
        {
            m_CurrentState.OnUserRequestedShutdown();
        }
    }
}
