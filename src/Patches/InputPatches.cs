using System;
using System.Reflection;
using CrawlOnline.Net;
using CrawlOnline.Sync;
using HarmonyLib;
using InControl;
using UnityEngine;

namespace CrawlOnline.Patches
{
    /// <summary>
    /// Captures local physical input (keyboard/gamepad/mouse) and injects synchronized
    /// network inputs into SystemInput.m_controllerInput[0..3] and m_playerInput[0..3].
    /// </summary>
    [HarmonyPatch(typeof(SystemInput), "UpdateInternal")]
    public static class SystemInputUpdatePatch
    {
        private static readonly FieldInfo FiControllerInput = AccessTools.Field(typeof(SystemInput), "m_controllerInput");
        private static readonly FieldInfo FiPlayerInput = AccessTools.Field(typeof(SystemInput), "m_playerInput");
        private static readonly FieldInfo FiInput = AccessTools.Field(typeof(SystemInput), "m_input");
        private static readonly FieldInfo FiInputDown = AccessTools.Field(typeof(SystemInput), "m_inputDown");
        private static readonly FieldInfo FiInputUp = AccessTools.Field(typeof(SystemInput), "m_inputUp");
        private static readonly FieldInfo FiMouseDirection = AccessTools.Field(typeof(SystemInput), "m_mouseDirection");
        private static readonly FieldInfo FiMouseActive = AccessTools.Field(typeof(SystemInput), "m_mouseCursorActive");

        private static bool _ciFieldsCached;
        private static FieldInfo _fiCiAxes;
        private static FieldInfo _fiCiInput;
        private static FieldInfo _fiCiInputDown;
        private static FieldInfo _fiCiInputUp;
        private static FieldInfo _fiCiIdleTime;

        private static void EnsureControllerInputFields(object controllerInputObj)
        {
            if (_ciFieldsCached || controllerInputObj == null) return;
            Type t = controllerInputObj.GetType();
            _fiCiAxes = AccessTools.Field(t, "m_axes");
            _fiCiInput = AccessTools.Field(t, "m_input");
            _fiCiInputDown = AccessTools.Field(t, "m_inputDown");
            _fiCiInputUp = AccessTools.Field(t, "m_inputUp");
            _fiCiIdleTime = AccessTools.Field(t, "m_idleTime");
            _ciFieldsCached = true;
        }

        [HarmonyPostfix]
        public static void Postfix(SystemInput __instance)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null)
            {
                return;
            }

            Array controllerInputs = FiControllerInput != null ? FiControllerInput.GetValue(__instance) as Array : null;
            Array playerInputs = FiPlayerInput != null ? FiPlayerInput.GetValue(__instance) as Array : null;
            if (controllerInputs == null || playerInputs == null || controllerInputs.Length < 4 || playerInputs.Length < 4)
            {
                return;
            }

            bool uiBlocking = mgr.UI != null && mgr.UI.ShouldBlockGameInput;

            if (!mgr.Session.IsInGameOrLoading || mgr.Session.State != SessionState.InGame)
            {
                // When offline or in lobby, still prevent typing/clicking inside our IMGUI window from hitting Crawl's menu
                if (uiBlocking)
                {
                    ClearRange(controllerInputs, 0, controllerInputs.Length);
                    if (FiInput != null) FiInput.SetValue(__instance, new BitMask(0));
                    if (FiInputDown != null) FiInputDown.SetValue(__instance, new BitMask(0));
                    if (FiInputUp != null) FiInputUp.SetValue(__instance, new BitMask(0));
                }
                return;
            }

            // Capture merged local physical input (unless IMGUI window holds focus/capture)
            byte buttons = 0;
            float ax = 0f;
            float ay = 0f;

            if (!uiBlocking)
            {
                CaptureLocalInput(__instance, out buttons, out ax, out ay);
            }

            // Send local input and update host-bundled or local resolved inputs
            mgr.Session.SubmitLocalPhysicalInput(buttons, ax, ay);

            // Inject synchronized network inputs into Controller1..4 and m_playerInput[0..3]
            BitMask aggInput = new BitMask(0);
            BitMask aggDown = new BitMask(0);
            BitMask aggUp = new BitMask(0);

            for (int slot = 0; slot < NetConstants.MAX_PLAYERS; slot++)
            {
                RosterSlotData rosterSlot = mgr.Session.GetSlot(slot);
                if (!rosterSlot.Occupied || rosterSlot.IsBot) continue;

                ResolvedInput ri = mgr.Session.ConsumeResolvedInput(slot);
                object ci = controllerInputs.GetValue(slot);
                if (ci == null) continue;
                EnsureControllerInputFields(ci);

                if (_fiCiAxes != null) _fiCiAxes.SetValue(ci, new Vector2(ri.MoveX, ri.MoveY));
                if (_fiCiInput != null) _fiCiInput.SetValue(ci, new BitMask(ri.Buttons));
                if (_fiCiInputDown != null) _fiCiInputDown.SetValue(ci, new BitMask(ri.ButtonsDown));
                if (_fiCiInputUp != null) _fiCiInputUp.SetValue(ci, new BitMask(ri.ButtonsUp));
                if (ri.Buttons != 0 && _fiCiIdleTime != null) _fiCiIdleTime.SetValue(ci, 0f);

                playerInputs.SetValue(ci, slot);

                aggInput.Value |= ri.Buttons;
                aggDown.Value |= ri.ButtonsDown;
                aggUp.Value |= ri.ButtonsUp;
            }

            // Suppress stray local keyboard/mouse input on slots 4..8 during active online match
            ClearRange(controllerInputs, 4, controllerInputs.Length);

            if (FiInput != null) FiInput.SetValue(__instance, aggInput);
            if (FiInputDown != null) FiInputDown.SetValue(__instance, aggDown);
            if (FiInputUp != null) FiInputUp.SetValue(__instance, aggUp);
        }

        private static void ClearRange(Array controllerInputs, int start, int end)
        {
            for (int i = start; i < end; i++)
            {
                object ci = controllerInputs.GetValue(i);
                if (ci == null) continue;
                EnsureControllerInputFields(ci);
                if (_fiCiAxes != null) _fiCiAxes.SetValue(ci, Vector2.zero);
                if (_fiCiInput != null) _fiCiInput.SetValue(ci, new BitMask(0));
                if (_fiCiInputDown != null) _fiCiInputDown.SetValue(ci, new BitMask(0));
                if (_fiCiInputUp != null) _fiCiInputUp.SetValue(ci, new BitMask(0));
            }
        }

        private static void CaptureLocalInput(SystemInput sys, out byte buttons, out float ax, out float ay)
        {
            buttons = 0;
            ax = 0f;
            ay = 0f;

            // Keyboard (arrows + WASD)
            if (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A)) ax -= 1f;
            if (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D)) ax += 1f;
            if (Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.W)) ay += 1f;
            if (Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.S)) ay -= 1f;

            if (Input.GetKey(KeyCode.X) || Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.J))
                buttons |= InputBits.Action;
            if (Input.GetKey(KeyCode.Z) || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.K))
                buttons |= InputBits.Alt;
            if (Input.GetKey(KeyCode.Return))
                buttons |= InputBits.Start;

            // Primary local gamepad via InControl
            if (InputManager.Devices != null && InputManager.Devices.Count > 0)
            {
                InputDevice dev = InputManager.ActiveDevice;
                if (dev != null && dev != InputDevice.Null)
                {
                    Vector2 dir = new Vector2(dev.Direction.X, dev.Direction.Y);
                    if (dir.sqrMagnitude > 0.04f)
                    {
                        ax = dir.x;
                        ay = dir.y;
                    }
                    if (dev.Action1.IsPressed) buttons |= InputBits.Action;
                    if (dev.Action2.IsPressed) buttons |= InputBits.Alt;
                    InputControl cmd = dev.GetControl(InputControlType.Command);
                    if ((cmd != InputControl.Null && cmd.IsPressed) || dev.Action4.IsPressed)
                    {
                        buttons |= InputBits.Start;
                    }
                }
            }

            // Mouse aim + click fallback when mouse cursor is active in Crawl
            bool mouseActive = FiMouseActive != null && (bool)FiMouseActive.GetValue(sys);
            if (mouseActive && FiMouseDirection != null)
            {
                Vector2 md = (Vector2)FiMouseDirection.GetValue(sys);
                if (ax == 0f && ay == 0f && md.sqrMagnitude > 0.01f)
                {
                    ax = md.x;
                    ay = md.y;
                }
                if (Input.GetMouseButton(0)) buttons |= InputBits.Action;
                if (Input.GetMouseButton(1)) buttons |= InputBits.Alt;
            }

            // Normalize diagonal axes
            float magSq = ax * ax + ay * ay;
            if (magSq > 1f)
            {
                float inv = 1f / Mathf.Sqrt(magSq);
                ax *= inv;
                ay *= inv;
            }

            if (ax < -0.5f) buttons |= InputBits.Left;
            if (ax > 0.5f) buttons |= InputBits.Right;
            if (ay > 0.5f) buttons |= InputBits.Up;
            if (ay < -0.5f) buttons |= InputBits.Down;
        }
    }

    [HarmonyPatch(typeof(SystemInput), "UpdateMouseInput", new Type[0])]
    public static class SystemInputUpdateMousePatch
    {
        private static readonly FieldInfo FiMouseCursorActive = AccessTools.Field(typeof(SystemInput), "m_mouseCursorActive");
        private static readonly FieldInfo FiMouseCursor = AccessTools.Field(typeof(SystemInput), "m_mouseCursor");
        private static readonly FieldInfo FiMouseDirIndicator = AccessTools.Field(typeof(SystemInput), "m_mouseDirectionIndicator");

        [HarmonyPrefix]
        public static bool Prefix(SystemInput __instance)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr == null || mgr.UI == null || !mgr.UI.IsWindowVisible)
            {
                return true;
            }

            // Unlock mouse for IMGUI interaction and hide both OS cursor and Crawl's sprite cursor
            // so OnlineUI's guaranteed software arrow cursor renders cleanly on Windows & Linux.
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = false;

            if (FiMouseCursorActive != null)
            {
                FiMouseCursorActive.SetValue(__instance, false);
            }
            if (FiMouseCursor != null)
            {
                GameObject go = FiMouseCursor.GetValue(__instance) as GameObject;
                if (go != null && go.activeSelf) go.SetActive(false);
            }
            if (FiMouseDirIndicator != null)
            {
                Component ind = FiMouseDirIndicator.GetValue(__instance) as Component;
                if (ind != null && ind.gameObject != null && ind.gameObject.activeSelf)
                {
                    ind.gameObject.SetActive(false);
                }
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(SystemPlayers), "CheckAssignmentInput", new Type[] { typeof(bool), typeof(bool) })]
    public static class DisableAssignmentInputOnlinePatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInLobbyOrGame)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemPlayers), "CheckDropInInput", new Type[] { typeof(bool), typeof(bool) })]
    public static class DisableDropInInputOnlinePatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInLobbyOrGame)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemInput), "GetShouldPause", new Type[] { typeof(int) })]
    public static class SyncedPausePlayerPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInGameOrLoading)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SystemInput), "GetShouldPause", new Type[0])]
    public static class SyncedPauseGlobalPatch
    {
        [HarmonyPrefix]
        public static bool Prefix(ref bool __result)
        {
            OnlineManager mgr = OnlineManager.Instance;
            if (mgr != null && mgr.Session.IsInGameOrLoading)
            {
                __result = false;
                return false;
            }
            return true;
        }
    }
}
