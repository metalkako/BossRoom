using System;
using TMPro;
using Unity.BossRoom.UnityServices.Sessions;
using UnityEngine;
using UnityEngine.UI;
using VContainer;

namespace Unity.BossRoom.Gameplay.UI
{
    public class RoomNameBox : MonoBehaviour
    {
        [SerializeField]
        TextMeshProUGUI m_RoomNameText;
        [SerializeField]
        Button m_CopyToClipboardButton;

        LocalSession m_LocalSession;
        string m_SessionCode;

        [Inject]
        private void InjectDependencies(LocalSession localSession)
        {
            m_LocalSession = localSession;
            m_LocalSession.changed += UpdateUI;
        }

        void Awake()
        {
            gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            if (m_LocalSession != null)
            {
                m_LocalSession.changed -= UpdateUI;
            }
        }

        private void UpdateUI(LocalSession localSession)
        {
            gameObject.SetActive(false);
        }

        public void CopyToClipboard()
        {
            GUIUtility.systemCopyBuffer = m_SessionCode;
        }
    }
}
