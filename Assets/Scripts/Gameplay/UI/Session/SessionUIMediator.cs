using System;
using Unity.BossRoom.Gameplay.Configuration;
using TMPro;
using Unity.BossRoom.ConnectionManagement;
using Unity.BossRoom.Infrastructure;
using Unity.BossRoom.UnityServices.Auth;
using Unity.BossRoom.UnityServices.Sessions;
using Unity.Services.Core;
using Unity.Services.Multiplayer;
using UnityEngine;
using VContainer;

namespace Unity.BossRoom.Gameplay.UI
{
    public class SessionUIMediator : MonoBehaviour
    {
        [SerializeField]
        CanvasGroup m_CanvasGroup;
        [SerializeField]
        SessionJoiningUI m_SessionJoiningUI;
        [SerializeField]
        SessionCreationUI m_SessionCreationUI;
        [SerializeField]
        UITinter m_JoinToggleHighlight;
        [SerializeField]
        UITinter m_JoinToggleTabBlocker;
        [SerializeField]
        UITinter m_CreateToggleHighlight;
        [SerializeField]
        UITinter m_CreateToggleTabBlocker;
        [SerializeField]
        TextMeshProUGUI m_PlayerNameLabel;
        [SerializeField]
        GameObject m_LoadingSpinner;

        AuthenticationServiceFacade m_AuthenticationServiceFacade;
        MultiplayerServicesFacade m_MultiplayerServicesFacade;
        LocalSessionUser m_LocalUser;
        LocalSession m_LocalSession;
        NameGenerationData m_NameGenerationData;
        ConnectionManager m_ConnectionManager;
        ISubscriber<ConnectStatus> m_ConnectStatusSubscriber;

        const string k_DefaultSessionName = "no-name";
        const int k_MaxPlayers = 4;

        public event Action<bool> MatchmakingFinished;

        ISession m_Session;

        [Inject]
        void InjectDependenciesAndInitialize(
            AuthenticationServiceFacade authenticationServiceFacade,
            MultiplayerServicesFacade multiplayerServicesFacade,
            LocalSessionUser localUser,
            LocalSession localSession,
            NameGenerationData nameGenerationData,
            ISubscriber<ConnectStatus> connectStatusSub,
            ConnectionManager connectionManager
        )
        {
            m_AuthenticationServiceFacade = authenticationServiceFacade;
            m_NameGenerationData = nameGenerationData;
            m_LocalUser = localUser;
            m_MultiplayerServicesFacade = multiplayerServicesFacade;
            m_LocalSession = localSession;
            m_ConnectionManager = connectionManager;
            m_ConnectStatusSubscriber = connectStatusSub;
            RegenerateName();

            m_ConnectStatusSubscriber.Subscribe(OnConnectStatus);
        }

        void OnConnectStatus(ConnectStatus status)
        {
            if (status is ConnectStatus.GenericDisconnect or ConnectStatus.StartClientFailed or ConnectStatus.StartHostFailed)
            {
                UnblockUIAfterLoadingIsComplete();
                MatchmakingFinished?.Invoke(false);
            }
        }

        void OnDestroy()
        {
            m_ConnectStatusSubscriber?.Unsubscribe(OnConnectStatus);
        }

        // Multiplayer Services SDK calls done from UI
        public async void CreateSessionRequest(string sessionName, bool isPrivate)
        {
            // before sending request, populate an empty session name, if necessary
            if (string.IsNullOrEmpty(sessionName))
            {
                sessionName = k_DefaultSessionName;
            }

            BlockUIWhileLoadingIsInProgress();

            var playerIsAuthorized = await m_AuthenticationServiceFacade.EnsurePlayerIsAuthorized();

            if (!playerIsAuthorized)
            {
                UnblockUIAfterLoadingIsComplete();
                MatchmakingFinished?.Invoke(false);
                return;
            }

            m_ConnectionManager.BeginRelayMatchmaking(m_LocalUser.DisplayName);

            var result = await m_MultiplayerServicesFacade.TryCreateSessionAsync(sessionName, k_MaxPlayers, isPrivate);

            HandleSessionJoinResult(result);
        }

        public async void QuerySessionRequest(bool blockUI)
        {
            if (Unity.Services.Core.UnityServices.State != ServicesInitializationState.Initialized)
            {
                return;
            }

            if (blockUI)
            {
                BlockUIWhileLoadingIsInProgress();
            }

            var playerIsAuthorized = await m_AuthenticationServiceFacade.EnsurePlayerIsAuthorized();

            if (blockUI && !playerIsAuthorized)
            {
                UnblockUIAfterLoadingIsComplete();
                return;
            }

            await m_MultiplayerServicesFacade.RetrieveAndPublishSessionListAsync();

            if (blockUI)
            {
                UnblockUIAfterLoadingIsComplete();
            }
        }

        public async void JoinSessionWithCodeRequest(string sessionCode)
        {
            BlockUIWhileLoadingIsInProgress();

            var playerIsAuthorized = await m_AuthenticationServiceFacade.EnsurePlayerIsAuthorized();

            if (!playerIsAuthorized)
            {
                UnblockUIAfterLoadingIsComplete();
                MatchmakingFinished?.Invoke(false);
                return;
            }

            m_ConnectionManager.BeginRelayMatchmaking(m_LocalUser.DisplayName);

            var result = await m_MultiplayerServicesFacade.TryJoinSessionByCodeAsync(sessionCode);

            HandleSessionJoinResult(result);
        }

        public async void JoinSessionRequest(ISessionInfo sessionInfo)
        {
            BlockUIWhileLoadingIsInProgress();

            var playerIsAuthorized = await m_AuthenticationServiceFacade.EnsurePlayerIsAuthorized();

            if (!playerIsAuthorized)
            {
                UnblockUIAfterLoadingIsComplete();
                MatchmakingFinished?.Invoke(false);
                return;
            }

            m_ConnectionManager.BeginRelayMatchmaking(m_LocalUser.DisplayName);

            var result = await m_MultiplayerServicesFacade.TryJoinSessionByNameAsync(sessionInfo.Id);

            HandleSessionJoinResult(result);
        }

        public async void QuickJoinRequest()
        {
            BlockUIWhileLoadingIsInProgress();

            var playerIsAuthorized = await m_AuthenticationServiceFacade.EnsurePlayerIsAuthorized();

            if (!playerIsAuthorized)
            {
                UnblockUIAfterLoadingIsComplete();
                MatchmakingFinished?.Invoke(false);
                return;
            }

            m_ConnectionManager.BeginRelayMatchmaking(m_LocalUser.DisplayName);

            var result = await m_MultiplayerServicesFacade.TryQuickJoinSessionAsync();

            HandleSessionJoinResult(result);
        }

        void HandleSessionJoinResult((bool Success, ISession Session) result)
        {
            if (result.Success)
            {
                OnJoinedSession(result.Session);
            }
            else
            {
                m_ConnectionManager.RequestShutdown();
                UnblockUIAfterLoadingIsComplete();
                MatchmakingFinished?.Invoke(false);
            }
        }

        void OnJoinedSession(ISession remoteSession)
        {
            m_MultiplayerServicesFacade.SetRemoteSession(remoteSession);
            m_ConnectionManager.CompleteRelayMatchmaking(remoteSession.IsHost);
            MatchmakingFinished?.Invoke(true);
        }

        //show/hide UI

        public void Show()
        {
            Hide();
        }

        public void Hide()
        {
            if (m_CanvasGroup)
            {
                m_CanvasGroup.alpha = 0f;
                m_CanvasGroup.interactable = false;
                m_CanvasGroup.blocksRaycasts = false;
            }

            if (m_SessionCreationUI)
            {
                m_SessionCreationUI.Hide();
            }

            if (m_SessionJoiningUI)
            {
                m_SessionJoiningUI.Hide();
            }
        }

        public void ToggleJoinSessionUI()
        {
            Hide();
        }

        public void ToggleCreateSessionUI()
        {
            Hide();
        }

        public void RegenerateName()
        {
            if (m_NameGenerationData == null || m_LocalUser == null)
            {
                return;
            }

            m_LocalUser.DisplayName = m_NameGenerationData.GenerateName();
            if (m_PlayerNameLabel)
            {
                m_PlayerNameLabel.text = m_LocalUser.DisplayName;
            }
        }

        void BlockUIWhileLoadingIsInProgress()
        {
            Hide();
        }

        void UnblockUIAfterLoadingIsComplete()
        {
            Hide();
        }
    }
}
