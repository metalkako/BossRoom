using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Unity.BossRoom.CameraUtils
{
    /// <summary>
    /// Orbits the gameplay camera when the player drags on the right side of the screen.
    /// </summary>
    public class MobileCameraDrag : MonoBehaviour
    {
        const string k_CMCameraTag = "CMCamera";
        const float k_YawSensitivity = 0.18f;
        const float k_PitchSensitivity = 0.0035f;

        CinemachineOrbitalFollow m_OrbitalFollow;
        bool m_Dragging;
        Vector2 m_LastPosition;

        void LateUpdate()
        {
            if (!TryGetOrbitalFollow())
            {
                return;
            }

            if (!TryReadPointer(out var pressed, out var position))
            {
                m_Dragging = false;
                return;
            }

            if (!pressed)
            {
                m_Dragging = false;
                return;
            }

            if (!m_Dragging)
            {
                if (position.x < Screen.width * 0.45f || IsPointerOverUI())
                {
                    return;
                }

                m_Dragging = true;
                m_LastPosition = position;
                return;
            }

            var delta = position - m_LastPosition;
            m_LastPosition = position;

            m_OrbitalFollow.HorizontalAxis.Value += delta.x * k_YawSensitivity;
            m_OrbitalFollow.VerticalAxis.Value = Mathf.Clamp01(
                m_OrbitalFollow.VerticalAxis.Value - delta.y * k_PitchSensitivity);
        }

        bool TryGetOrbitalFollow()
        {
            if (m_OrbitalFollow != null)
            {
                return true;
            }

            var cameraObject = GameObject.FindGameObjectWithTag(k_CMCameraTag);
            if (cameraObject == null)
            {
                return false;
            }

            m_OrbitalFollow = cameraObject.GetComponent<CinemachineOrbitalFollow>();
            return m_OrbitalFollow != null;
        }

        static bool TryReadPointer(out bool pressed, out Vector2 position)
        {
            var touchscreen = Touchscreen.current;
            if (touchscreen != null && touchscreen.primaryTouch.press.isPressed)
            {
                pressed = true;
                position = touchscreen.primaryTouch.position.ReadValue();
                return true;
            }

            var mouse = Mouse.current;
            if (mouse != null)
            {
                pressed = mouse.leftButton.isPressed;
                position = mouse.position.ReadValue();
                return true;
            }

            pressed = false;
            position = Vector2.zero;
            return false;
        }

        static bool IsPointerOverUI()
        {
            if (EventSystem.current == null)
            {
                return false;
            }

            var touchscreen = Touchscreen.current;
            if (touchscreen != null && touchscreen.primaryTouch.press.isPressed)
            {
                return EventSystem.current.IsPointerOverGameObject(touchscreen.primaryTouch.touchId.ReadValue());
            }

            return EventSystem.current.IsPointerOverGameObject();
        }
    }
}
