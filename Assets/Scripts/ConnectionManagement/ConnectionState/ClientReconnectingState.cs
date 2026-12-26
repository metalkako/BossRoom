using System;
using System.Collections;
using Unity.BossRoom.Infrastructure;
using Unity.BossRoom.UnityServices.Sessions;
using UnityEngine;
using VContainer;

namespace Unity.BossRoom.ConnectionManagement
{
    /// <summary>
    /// Connection state corresponding to a client attempting to reconnect to a server. It keeps trying for
    /// ConnectionManager.k_ReconnectWaitSeconds, using ReconnectToSessionAsync for online sessions. If it succeeds, it
    /// transitions to the ClientConnected state. If the host is gone or the wait expires, it transitions to Offline.
    /// </summary>
    class ClientReconnectingState : ClientConnectingState
    {
        [Inject]
        IPublisher<ReconnectMessage> m_ReconnectMessagePublisher;
        [Inject]
        MultiplayerServicesFacade m_MultiplayerServicesFacade;

        Coroutine m_ReconnectCoroutine;
        float m_ReconnectDeadline;
        int m_NbAttempts;

        const float k_TimeBeforeFirstAttempt = 1;
        const float k_TimeBetweenAttempts = 2;

        public override void Enter()
        {
            m_NbAttempts = 0;
            m_ReconnectDeadline = Time.realtimeSinceStartup + ConnectionManager.k_ReconnectWaitSeconds;
            m_ConnectionManager.SetMatchPaused(false);
            m_ReconnectMessagePublisher.Publish(new ReconnectMessage(0, 1));
            m_ReconnectCoroutine = m_ConnectionManager.StartCoroutine(ReconnectCoroutine());
        }

        public override void Exit()
        {
            if (m_ReconnectCoroutine != null)
            {
                m_ConnectionManager.StopCoroutine(m_ReconnectCoroutine);
                m_ReconnectCoroutine = null;
            }
            m_ReconnectMessagePublisher.Publish(new ReconnectMessage(1, 1));
        }

        public override void OnClientConnected(ulong _)
        {
            m_ConnectionManager.ChangeState(m_ConnectionManager.m_ClientConnected);
        }

        public override void OnUserRequestedShutdown()
        {
            m_ConnectStatusPublisher.Publish(ConnectStatus.UserRequestedDisconnect);
            m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
        }

        public override void OnTransportFailure()
        {
            if (HasReconnectTimeLeft())
            {
                RestartReconnectCoroutine();
            }
            else
            {
                GiveUpReconnecting(ConnectStatus.GenericDisconnect);
            }
        }

        public override void OnClientDisconnect(ulong _)
        {
            var disconnectReason = m_ConnectionManager.NetworkManager.DisconnectReason;
            if (!string.IsNullOrEmpty(disconnectReason) && !IsHostGoneReason(disconnectReason))
            {
                var connectStatus = JsonUtility.FromJson<ConnectStatus>(disconnectReason);
                m_ConnectStatusPublisher.Publish(connectStatus);
                switch (connectStatus)
                {
                    case ConnectStatus.UserRequestedDisconnect:
                    case ConnectStatus.HostEndedSession:
                    case ConnectStatus.ServerFull:
                    case ConnectStatus.IncompatibleBuildType:
                    case ConnectStatus.GenericDisconnect:
                        m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
                        return;
                }
            }

            if (IsHostGoneReason(disconnectReason) || !HasReconnectTimeLeft())
            {
                GiveUpReconnecting(ConnectStatus.GenericDisconnect);
                return;
            }

            RestartReconnectCoroutine();
        }

        IEnumerator ReconnectCoroutine()
        {
            if (m_NbAttempts > 0)
            {
                yield return new WaitForSecondsRealtime(k_TimeBetweenAttempts);
            }

            if (!HasReconnectTimeLeft())
            {
                GiveUpReconnecting(ConnectStatus.GenericDisconnect);
                yield break;
            }

            Debug.Log("Lost connection to host, trying to reconnect...");

            m_ConnectionManager.NetworkManager.Shutdown();

            yield return new WaitWhile(() => m_ConnectionManager.NetworkManager.ShutdownInProgress);
            m_ReconnectMessagePublisher.Publish(new ReconnectMessage(0, 1));

            if (m_NbAttempts == 0)
            {
                yield return new WaitForSecondsRealtime(k_TimeBeforeFirstAttempt);
            }

            if (!HasReconnectTimeLeft())
            {
                GiveUpReconnecting(ConnectStatus.GenericDisconnect);
                yield break;
            }

            m_NbAttempts++;
            var reconnectingSetupTask = m_ConnectionMethod.SetupClientReconnectionAsync();
            yield return new WaitUntil(() => reconnectingSetupTask.IsCompleted || !HasReconnectTimeLeft());

            if (!HasReconnectTimeLeft() && !reconnectingSetupTask.IsCompleted)
            {
                GiveUpReconnecting(ConnectStatus.GenericDisconnect);
                yield break;
            }

            if (reconnectingSetupTask.IsFaulted)
            {
                if (HasReconnectTimeLeft())
                {
                    OnClientDisconnect(0);
                }
                else
                {
                    GiveUpReconnecting(ConnectStatus.GenericDisconnect);
                }

                yield break;
            }

            if (reconnectingSetupTask.Result.success)
            {
                // If this fails, the OnClientDisconnect callback will be invoked by Netcode
                ConnectClientAsync();
                yield return WaitForReconnectOrHostLoss();
            }
            else if (!reconnectingSetupTask.Result.shouldTryAgain)
            {
                // Session is gone: the host dropped or the match already ended.
                GiveUpReconnecting(ConnectStatus.GenericDisconnect);
            }
            else
            {
                OnClientDisconnect(0);
            }
        }

        IEnumerator WaitForReconnectOrHostLoss()
        {
            const float k_HostLossWatchSeconds = 8f;
            var watchDeadline = Time.realtimeSinceStartup + k_HostLossWatchSeconds;

            while (HasReconnectTimeLeft() && Time.realtimeSinceStartup < watchDeadline)
            {
                if (m_ConnectionManager.NetworkManager.IsConnectedClient)
                {
                    yield break;
                }

                yield return null;
            }

            if (m_ConnectionManager.NetworkManager.IsConnectedClient)
            {
                yield break;
            }

            var availabilityTask = m_MultiplayerServicesFacade.CheckHostAvailabilityAsync();
            yield return new WaitUntil(() => availabilityTask.IsCompleted);

            if (m_ConnectionManager.NetworkManager.IsConnectedClient)
            {
                yield break;
            }

            if (availabilityTask.IsFaulted || availabilityTask.Result != HostAvailability.Alive)
            {
                // Session reconnect already succeeded, but NGO never came back. Host loss ends the match.
                GiveUpReconnecting(ConnectStatus.GenericDisconnect);
                yield break;
            }

            // Host is still reachable, so keep retrying until the 30s client-drop window ends.
            OnClientDisconnect(0);
        }

        void RestartReconnectCoroutine()
        {
            if (m_ReconnectCoroutine != null)
            {
                m_ConnectionManager.StopCoroutine(m_ReconnectCoroutine);
            }

            m_ReconnectCoroutine = m_ConnectionManager.StartCoroutine(ReconnectCoroutine());
        }

        bool HasReconnectTimeLeft()
        {
            return Time.realtimeSinceStartup < m_ReconnectDeadline;
        }

        static bool IsHostGoneReason(string disconnectReason)
        {
            return !string.IsNullOrEmpty(disconnectReason) &&
                   disconnectReason.IndexOf("host shutting down", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void GiveUpReconnecting(ConnectStatus status)
        {
            m_ConnectStatusPublisher.Publish(status);
            m_ConnectionManager.ChangeState(m_ConnectionManager.m_Offline);
        }
    }
}
