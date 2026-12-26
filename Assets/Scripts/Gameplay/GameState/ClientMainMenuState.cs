using System;
using TMPro;
using Unity.BossRoom.Gameplay.Configuration;
using Unity.BossRoom.Gameplay.UI;
using Unity.BossRoom.UnityServices.Auth;
using Unity.BossRoom.UnityServices.Sessions;
using Unity.BossRoom.Utils;
using Unity.Services.Authentication;
using UnityEngine;
using UnityEngine.UI;
using VContainer;
using VContainer.Unity;

namespace Unity.BossRoom.Gameplay.GameState
{
    /// <summary>
    /// Game Logic that runs when sitting at the MainMenu. This is likely to be "nothing", as no game has been started. But it is
    /// nonetheless important to have a game state, as the GameStateBehaviour system requires that all scenes have states.
    /// </summary>
    /// <remarks> OnNetworkSpawn() won't ever run, because there is no network connection at the main menu screen.
    /// Fortunately we know you are a client, because all players are clients when sitting at the main menu screen.
    /// </remarks>
    public class ClientMainMenuState : GameStateBehaviour
    {
        public override GameState ActiveState => GameState.MainMenu;

        const string k_MultiplayerLabel = "Multiplayer";
        const string k_SearchingLabel = "Buscando partida...";
        const string k_SearchFailedLabel = "No se pudo buscar partida";

        [SerializeField]
        NameGenerationData m_NameGenerationData;
        [SerializeField]
        SessionUIMediator m_SessionUIMediator;
        [SerializeField]
        IPUIMediator m_IPUIMediator;
        [SerializeField]
        Button m_SessionButton;
        [SerializeField]
        GameObject m_SignInSpinner;
        [SerializeField]
        UIProfileSelector m_UIProfileSelector;
        [SerializeField]
        UITooltipDetector m_UGSSetupTooltipDetector;

        [Inject]
        AuthenticationServiceFacade m_AuthServiceFacade;
        [Inject]
        LocalSessionUser m_LocalUser;
        [Inject]
        LocalSession m_LocalSession;
        [Inject]
        ProfileManager m_ProfileManager;

        Button m_ArcadeButton;
        TextMeshProUGUI m_MultiplayerButtonLabel;
        bool m_IsBusy;

        protected override void Awake()
        {
            base.Awake();

            if (m_SessionUIMediator)
            {
                m_SessionUIMediator.Hide();
            }

            if (m_IPUIMediator)
            {
                m_IPUIMediator.Hide();
            }

            if (m_UGSSetupTooltipDetector)
            {
                m_UGSSetupTooltipDetector.enabled = false;
            }

            CacheMenuButtons();
            DisableDecorativeMenuRaycasts();
            SetBusy(false);
        }

        static void DisableDecorativeMenuRaycasts()
        {
            var title = GameObject.Find("Title");
            if (!title)
            {
                return;
            }

            foreach (var graphic in title.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
            {
                graphic.raycastTarget = false;
            }
        }

        protected override void Configure(IContainerBuilder builder)
        {
            base.Configure(builder);
            builder.RegisterComponent(m_NameGenerationData);
            builder.RegisterComponent(m_SessionUIMediator);
            builder.RegisterComponent(m_IPUIMediator);
        }

        void CacheMenuButtons()
        {
            if (m_SessionButton)
            {
                m_SessionButton.gameObject.SetActive(true);
                m_SessionButton.interactable = true;
                m_MultiplayerButtonLabel = m_SessionButton.GetComponentInChildren<TextMeshProUGUI>(true);
            }

            foreach (var button in FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (button.gameObject.name is "Arcade Button" or "IP Start Button")
                {
                    m_ArcadeButton = button;
                    button.gameObject.SetActive(true);
                    button.interactable = true;
                    BindClickIfUnbound(button, OnArcadeClicked, nameof(OnArcadeClicked));
                }
                else if (button.gameObject.name == "Multiplayer Button")
                {
                    if (!m_SessionButton)
                    {
                        m_SessionButton = button;
                        m_MultiplayerButtonLabel = button.GetComponentInChildren<TextMeshProUGUI>(true);
                    }

                    button.gameObject.SetActive(true);
                    button.interactable = true;
                    BindClickIfUnbound(button, OnMultiplayerClicked, nameof(OnMultiplayerClicked));
                }
                else if (button.gameObject.name == "Profile Button")
                {
                    button.gameObject.SetActive(false);
                }
            }

            if (m_SessionButton)
            {
                BindClickIfUnbound(m_SessionButton, OnMultiplayerClicked, nameof(OnMultiplayerClicked));
            }
        }

        void BindClickIfUnbound(Button button, UnityEngine.Events.UnityAction action, string methodName)
        {
            for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
            {
                if (button.onClick.GetPersistentTarget(i) == this &&
                    button.onClick.GetPersistentMethodName(i) == methodName)
                {
                    return;
                }
            }

            button.onClick.RemoveListener(action);
            button.onClick.AddListener(action);
        }

        protected override void OnDestroy()
        {
            m_ProfileManager.onProfileChanged -= OnProfileChanged;
            base.OnDestroy();
        }

        async void OnProfileChanged()
        {
            if (!AuthenticationService.Instance.IsSignedIn)
            {
                return;
            }

            await m_AuthServiceFacade.SwitchProfileAndReSignInAsync(m_ProfileManager.Profile);

            m_LocalSession.RemoveUser(m_LocalUser);
            m_LocalUser.ID = AuthenticationService.Instance.PlayerId;
            m_LocalSession.AddUser(m_LocalUser);
        }

        protected override void Start()
        {
            base.Start();

            if (m_SessionUIMediator)
            {
                m_SessionUIMediator.Hide();
            }

            if (m_IPUIMediator)
            {
                m_IPUIMediator.Hide();
            }
        }

        public void OnArcadeClicked()
        {
            if (m_IsBusy)
            {
                return;
            }

            SetBusy(true);
            EnsureDisplayName();
            m_IPUIMediator.StartArcadeHost(m_LocalUser.DisplayName);
        }

        public async void OnMultiplayerClicked()
        {
            if (m_IsBusy)
            {
                return;
            }

            SetBusy(true);
            SetMultiplayerLabel(k_SearchingLabel);
            EnsureDisplayName();

            try
            {
                var signedIn = await SignInAnonymouslyForMultiplayer();
                if (!signedIn)
                {
                    ShowMultiplayerFailure();
                    return;
                }

                if (!m_SessionUIMediator)
                {
                    ShowMultiplayerFailure();
                    return;
                }

                m_SessionUIMediator.QuickJoinRequest();
            }
            catch (Exception)
            {
                ShowMultiplayerFailure();
            }
        }

        async System.Threading.Tasks.Task<bool> SignInAnonymouslyForMultiplayer()
        {
            var unityAuthenticationInitOptions =
                m_AuthServiceFacade.GenerateAuthenticationOptions(m_ProfileManager.Profile);

            await m_AuthServiceFacade.InitializeAndSignInAsync(unityAuthenticationInitOptions);

            if (!AuthenticationService.Instance.IsSignedIn)
            {
                await AuthenticationService.Instance.SignInAnonymouslyAsync();
            }

            if (!AuthenticationService.Instance.IsSignedIn)
            {
                return false;
            }

            m_LocalUser.ID = AuthenticationService.Instance.PlayerId;
            m_LocalSession.AddUser(m_LocalUser);
            m_ProfileManager.onProfileChanged -= OnProfileChanged;
            m_ProfileManager.onProfileChanged += OnProfileChanged;
            return true;
        }

        void EnsureDisplayName()
        {
            if (string.IsNullOrEmpty(m_LocalUser.DisplayName))
            {
                m_LocalUser.DisplayName = m_NameGenerationData.GenerateName();
            }
        }

        public void OnStartClicked()
        {
            OnMultiplayerClicked();
        }

        public void OnDirectIPClicked()
        {
            OnArcadeClicked();
        }

        public void OnChangeProfileClicked()
        {
            m_UIProfileSelector.Show();
        }

        void SetBusy(bool isBusy)
        {
            m_IsBusy = isBusy;

            if (m_ArcadeButton)
            {
                m_ArcadeButton.interactable = !isBusy;
            }

            if (m_SessionButton)
            {
                m_SessionButton.interactable = !isBusy;
            }

            if (m_SignInSpinner)
            {
                m_SignInSpinner.SetActive(isBusy);
            }

            if (!isBusy)
            {
                SetMultiplayerLabel(k_MultiplayerLabel);
            }
        }

        void SetMultiplayerLabel(string label)
        {
            if (m_MultiplayerButtonLabel)
            {
                m_MultiplayerButtonLabel.text = label;
            }
        }

        void OnEnable()
        {
            if (m_SessionUIMediator)
            {
                m_SessionUIMediator.MatchmakingFinished += OnMatchmakingFinished;
            }
        }

        void OnDisable()
        {
            if (m_SessionUIMediator)
            {
                m_SessionUIMediator.MatchmakingFinished -= OnMatchmakingFinished;
            }
        }

        void OnMatchmakingFinished(bool succeeded)
        {
            if (!succeeded)
            {
                ShowMultiplayerFailure();
            }
        }

        void ShowMultiplayerFailure()
        {
            SetBusy(false);
            SetMultiplayerLabel(k_SearchFailedLabel);
        }
    }
}
