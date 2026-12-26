using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Unity.BossRoom.Gameplay.UserInput
{
    /// <summary>
    /// Pointer helpers that stay reliable with multi-touch on mobile.
    /// </summary>
    public static class MobilePointer
    {
        public static bool IsOverUI()
        {
            if (EventSystem.current == null)
            {
                return false;
            }

            var touchscreen = Touchscreen.current;
            if (touchscreen != null)
            {
                foreach (var touch in touchscreen.touches)
                {
                    if (!touch.press.isPressed)
                    {
                        continue;
                    }

                    if (EventSystem.current.IsPointerOverGameObject(touch.touchId.ReadValue()))
                    {
                        return true;
                    }
                }
            }

            return EventSystem.current.IsPointerOverGameObject();
        }

        public static Vector2 ReadStick()
        {
            var best = Vector2.zero;
            foreach (var gamepad in Gamepad.all)
            {
                var value = gamepad.leftStick.ReadValue();
                if (value.sqrMagnitude > best.sqrMagnitude)
                {
                    best = value;
                }
            }

            return best;
        }
    }
}
