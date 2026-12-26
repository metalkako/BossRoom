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
                // This client lost the connection. The host stays up and waits for ReconnectToSessionAsync.
                m_ConnectStatusPublisher.Publish(ConnectStatus.Reconnecting);
                m_ConnectionManager.ChangeState(m_ConnectionManager.m_ClientReconnecting);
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
