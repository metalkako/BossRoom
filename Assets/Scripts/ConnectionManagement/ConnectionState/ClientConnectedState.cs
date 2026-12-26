using System;
using System.Collections;
using Unity.BossRoom.Infrastructure;
using Unity.BossRoom.UnityServices.Sessions;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using VContainer;

namespace Unity.BossRoom.ConnectionManagement
{
    /// <summary>
    /// Connection state corresponding to a connected client. When being disconnected, transitions to the
    /// ClientReconnecting state if no reason is given, or to the Offline state.
    /// </summary>
    class ClientConnectedState : OnlineState
    {
        [Inject]
        protected MultiplayerServicesFacade m_MultiplayerServicesFacade;
        [Inject]
        IPublisher<ReconnectMessage> m_ReconnectMessagePublisher;

        bool m_PauseHandlersRegistered;
        Coroutine m_LeaveCoroutine;
        Coroutine m_DiagnoseDisconnectCoroutine;

        public override void Enter()
        {
            if (m_MultiplayerServicesFacade.CurrentUnitySession != null)
            {
                m_MultiplayerServicesFacade.BeginTracking();
            }

            RegisterPauseHandlers();
        }

        public override void Exit()
        {
            if (m_LeaveCoroutine != null)
            {
                m_ConnectionManager.StopCoroutine(m_LeaveCoroutine);
                m_LeaveCoroutine = null;
            }

            if (m_DiagnoseDisconnectCoroutine != null)
            {
                m_ConnectionManager.StopCoroutine(m_DiagnoseDisconnectCoroutine);
                m_DiagnoseDisconnectCoroutine = null;
            }

            UnregisterPauseHandlers();
        }

        public override void OnClientDisconnect(ulong _)
        {
            var disconnectReason = m_ConnectionManager.NetworkManager.DisconnectReason;
            if (IsHostGoneReason(disconnectReason))
            {
                PublishDisconnectStatus(disconnectReason);
                m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
                return;
            }

            if (string.IsNullOrEmpty(disconnectReason))
            {
                // Empty reason can mean this client dropped or the host crashed without a shutdown notice.
                StartDiagnoseUnexpectedDisconnect();
            }
            else
            {
                var connectStatus = JsonUtility.FromJson<ConnectStatus>(disconnectReason);
                m_ConnectStatusPublisher.Publish(connectStatus);
                m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
            }
        }

        public override void OnUserRequestedShutdown()
        {
            if (m_LeaveCoroutine != null)
            {
                return;
            }

            m_LeaveCoroutine = m_ConnectionManager.StartCoroutine(LeaveVoluntarilyCoroutine());
        }

        public override void OnTransportFailure()
        {
            StartDiagnoseUnexpectedDisconnect();
        }

        void StartDiagnoseUnexpectedDisconnect()
        {
            if (m_DiagnoseDisconnectCoroutine != null)
            {
                return;
            }

            m_DiagnoseDisconnectCoroutine = m_ConnectionManager.StartCoroutine(DiagnoseUnexpectedDisconnectCoroutine());
        }

        IEnumerator DiagnoseUnexpectedDisconnectCoroutine()
        {
            var availabilityTask = m_MultiplayerServicesFacade.CheckHostAvailabilityAsync();
            yield return new WaitUntil(() => availabilityTask.IsCompleted);

            m_DiagnoseDisconnectCoroutine = null;

            var hostGone = !availabilityTask.IsFaulted && availabilityTask.Result == HostAvailability.Gone;
            if (hostGone)
            {
                m_ConnectStatusPublisher.Publish(ConnectStatus.GenericDisconnect);
                m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
                yield break;
            }

            if (m_ConnectionManager.NetworkManager != null && m_ConnectionManager.NetworkManager.IsConnectedClient)
            {
                // Host availability probe restored the session network after a brief client drop.
                m_ConnectionManager.ChangeState(m_ConnectionManager.m_ClientConnected);
                yield break;
            }

            // Host still looks alive, or this is an Arcade/IP session: treat it as a client drop and wait to reconnect.
            m_ConnectStatusPublisher.Publish(ConnectStatus.Reconnecting);
            m_ConnectionManager.ChangeState(m_ConnectionManager.m_ClientReconnecting);
        }

        IEnumerator LeaveVoluntarilyCoroutine()
        {
            SendVoluntaryLeaveMessage();
            // Give the leave notice a frame to reach the host before NGO shutdown.
            yield return null;

            m_ConnectStatusPublisher.Publish(ConnectStatus.UserRequestedDisconnect);
            m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
            m_LeaveCoroutine = null;
        }

        void SendVoluntaryLeaveMessage()
        {
            var networkManager = m_ConnectionManager.NetworkManager;
            var messaging = networkManager != null ? networkManager.CustomMessagingManager : null;
            if (messaging == null || !networkManager.IsConnectedClient)
            {
                return;
            }

            using var writer = new FastBufferWriter(0, Allocator.Temp);
            messaging.SendNamedMessage(ConnectionManager.k_VoluntaryLeaveMessage, NetworkManager.ServerClientId, writer);
        }

        void RegisterPauseHandlers()
        {
            var messaging = m_ConnectionManager.NetworkManager.CustomMessagingManager;
            if (messaging == null || m_PauseHandlersRegistered)
            {
                return;
            }

            messaging.RegisterNamedMessageHandler(ConnectionManager.k_MatchPausedMessage, OnMatchPausedMessage);
            messaging.RegisterNamedMessageHandler(ConnectionManager.k_MatchResumedMessage, OnMatchResumedMessage);
            m_PauseHandlersRegistered = true;
        }

        void UnregisterPauseHandlers()
        {
            var messaging = m_ConnectionManager.NetworkManager != null
                ? m_ConnectionManager.NetworkManager.CustomMessagingManager
                : null;
            if (messaging == null || !m_PauseHandlersRegistered)
            {
                m_PauseHandlersRegistered = false;
                return;
            }

            messaging.UnregisterNamedMessageHandler(ConnectionManager.k_MatchPausedMessage);
            messaging.UnregisterNamedMessageHandler(ConnectionManager.k_MatchResumedMessage);
            m_PauseHandlersRegistered = false;
        }

        void OnMatchPausedMessage(ulong _, FastBufferReader __)
        {
            m_ConnectionManager.SetMatchPaused(true);
            m_ConnectStatusPublisher.Publish(ConnectStatus.Reconnecting);
            m_ReconnectMessagePublisher.Publish(new ReconnectMessage(0, 1));
        }

        void OnMatchResumedMessage(ulong _, FastBufferReader __)
        {
            m_ConnectionManager.SetMatchPaused(false);
            m_ReconnectMessagePublisher.Publish(new ReconnectMessage(1, 1));
        }

        static bool IsHostGoneReason(string disconnectReason)
        {
            return !string.IsNullOrEmpty(disconnectReason) &&
                   disconnectReason.IndexOf("host shutting down", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void PublishDisconnectStatus(string disconnectReason)
        {
            if (string.IsNullOrEmpty(disconnectReason) || IsHostGoneReason(disconnectReason))
            {
                m_ConnectStatusPublisher.Publish(ConnectStatus.GenericDisconnect);
                return;
            }

            var connectStatus = JsonUtility.FromJson<ConnectStatus>(disconnectReason);
            m_ConnectStatusPublisher.Publish(connectStatus);
        }
    }
}
