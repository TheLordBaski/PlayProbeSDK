// Copyright PlayProbe.io 2026. All rights reserved

using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace PlayProbe
{
    /// <summary>
    /// Keyboard checks that work under either input backend, without the SDK taking a hard dependency
    /// on <c>com.unity.inputsystem</c>.
    ///
    /// A project using the new Input System exclusively throws an <c>InvalidOperationException</c> from
    /// <c>UnityEngine.Input</c>, and a project on the legacy manager has no <c>Keyboard.current</c> —
    /// so the SDK's UI cannot just pick one. But naming <c>Unity.InputSystem</c> in the assembly
    /// definition would stop the SDK compiling in every project that does not have that package
    /// installed, which is most of them. So the new backend is reached by reflection, resolved once and
    /// cached.
    ///
    /// The cost is a handful of cached <c>MethodInfo</c> invocations per frame, and only while one of
    /// PlayProbe's own modal screens is open. Everything here degrades to "not pressed" rather than
    /// throwing into the game's update loop.
    /// </summary>
    internal static class PlayProbeInput
    {
        private const string KeyboardTypeName = "UnityEngine.InputSystem.Keyboard, Unity.InputSystem";

        private static bool _resolved;
        private static PropertyInfo _keyboardCurrent;
        private static PropertyInfo _escapeKey;
        private static PropertyInfo _backspaceKey;
        private static PropertyInfo _wasPressedThisFrame;

        /// <summary>True on the frame Escape goes down. Used to dismiss PlayProbe's modal screens.</summary>
        internal static bool WasCancelPressedThisFrame()
        {
            if (TryReadNewInputSystemKey(_escapeKey, out bool pressed))
            {
                return pressed;
            }

#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.Escape);
#else
            return false;
#endif
        }

        /// <summary>True on the frame Backspace goes down.</summary>
        internal static bool WasBackspacePressedThisFrame()
        {
            if (TryReadNewInputSystemKey(_backspaceKey, out bool pressed))
            {
                return pressed;
            }

#if ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.Backspace);
#else
            return false;
#endif
        }

        /// <summary>
        /// The system clipboard, or an empty string when it cannot be read. <c>GUIUtility</c> throws on
        /// some platforms (notably WebGL) rather than returning null.
        /// </summary>
        internal static string ReadClipboard()
        {
            try
            {
                return GUIUtility.systemCopyBuffer ?? string.Empty;
            }
            catch (Exception exception)
            {
                Debug.Log($"[PlayProbe] Clipboard is unavailable on this platform: {exception.Message}");
                return string.Empty;
            }
        }

        #region Browser clipboard

        // GUIUtility.systemCopyBuffer is write-only on WebGL — reading it hands back whatever Unity
        // itself last wrote, so on a fresh page it is always empty and ReadClipboard above can never
        // see what the tester copied. These reach the real browser clipboard through
        // Plugins/WebGL/PlayProbeClipboard.jslib. Off WebGL they compile to no-ops and callers fall
        // back to ReadClipboard.

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern void PlayProbeClipboardInit();
        [DllImport("__Internal")] private static extern void PlayProbeClipboardRequestRead();
        [DllImport("__Internal")] private static extern IntPtr PlayProbeClipboardTake();
        [DllImport("__Internal")] private static extern int PlayProbeClipboardWasDenied();
        [DllImport("__Internal")] private static extern void PlayProbeClipboardFree(IntPtr buffer);
#endif

        /// <summary>True when the clipboard has to be read asynchronously through the browser.</summary>
        internal static bool UsesBrowserClipboard
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// Starts listening for browser paste events. Safe to call repeatedly — the JS side installs
        /// its listener once.
        /// </summary>
        internal static void InitializeBrowserClipboard()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            try
            {
                PlayProbeClipboardInit();
            }
            catch (Exception exception)
            {
                Debug.Log($"[PlayProbe] Browser clipboard bridge unavailable: {exception.Message}");
            }
#endif
        }

        /// <summary>
        /// Asks the browser for the clipboard contents. Returns immediately; the text arrives at a
        /// later <see cref="TakeBrowserClipboardText"/> call, or never, if the user refuses.
        /// </summary>
        internal static void RequestBrowserClipboardRead()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            try
            {
                PlayProbeClipboardRequestRead();
            }
            catch (Exception exception)
            {
                Debug.Log($"[PlayProbe] Could not request the browser clipboard: {exception.Message}");
            }
#endif
        }

        /// <summary>
        /// Text pasted or read since the last call, or empty. Consuming clears it, so one paste is
        /// handled once.
        /// </summary>
        internal static string TakeBrowserClipboardText()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            IntPtr buffer = IntPtr.Zero;

            try
            {
                buffer = PlayProbeClipboardTake();
                return DecodeUtf8(buffer);
            }
            catch (Exception exception)
            {
                Debug.Log($"[PlayProbe] Could not read the browser clipboard: {exception.Message}");
                return string.Empty;
            }
            finally
            {
                // The JS side mallocs the string; without this every paste leaks a few bytes of the
                // heap for the rest of the session.
                if (buffer != IntPtr.Zero)
                {
                    try
                    {
                        PlayProbeClipboardFree(buffer);
                    }
                    catch (Exception)
                    {
                        /* Nothing useful to do about a failed free. */
                    }
                }
            }
#else
            return string.Empty;
#endif
        }

        // Marshal.PtrToStringUTF8 only exists on .NET Standard 2.1 and up, and the SDK ships into
        // projects set to whatever API compatibility level they like. Reading the bytes out by hand
        // uses nothing newer than .NET Standard 2.0.
        private static string DecodeUtf8(IntPtr buffer)
        {
            if (buffer == IntPtr.Zero)
            {
                return string.Empty;
            }

            int length = 0;
            while (Marshal.ReadByte(buffer, length) != 0)
            {
                length++;
            }

            if (length == 0)
            {
                return string.Empty;
            }

            byte[] bytes = new byte[length];
            Marshal.Copy(buffer, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }

        /// <summary>True when the browser refused a read request, so the tester needs telling.</summary>
        internal static bool BrowserClipboardWasDenied()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            try
            {
                return PlayProbeClipboardWasDenied() != 0;
            }
            catch (Exception)
            {
                return false;
            }
#else
            return false;
#endif
        }

        #endregion

        // Returns false when the new Input System is not present or no keyboard is connected, which is
        // the signal to fall back to the legacy manager.
        private static bool TryReadNewInputSystemKey(PropertyInfo keyProperty, out bool pressed)
        {
            pressed = false;

            EnsureResolved();

            if (keyProperty == null || _keyboardCurrent == null || _wasPressedThisFrame == null)
            {
                return false;
            }

            try
            {
                object keyboard = _keyboardCurrent.GetValue(null);
                if (keyboard == null)
                {
                    return false;
                }

                object key = keyProperty.GetValue(keyboard);
                if (key == null)
                {
                    return false;
                }

                pressed = (bool)_wasPressedThisFrame.GetValue(key);
                return true;
            }
            catch (Exception exception)
            {
                // Whatever went wrong, stop trying: fall back to the legacy path for the rest of the run
                // rather than throwing the same exception every frame.
                Debug.LogWarning($"[PlayProbe] Input System probe failed, using legacy input: {exception.Message}");
                _keyboardCurrent = null;
                return false;
            }
        }

        private static void EnsureResolved()
        {
            if (_resolved)
            {
                return;
            }

            _resolved = true;

            Type keyboardType = Type.GetType(KeyboardTypeName);
            if (keyboardType == null)
            {
                return;
            }

            _keyboardCurrent = keyboardType.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
            _escapeKey = keyboardType.GetProperty("escapeKey", BindingFlags.Public | BindingFlags.Instance);
            _backspaceKey = keyboardType.GetProperty("backspaceKey", BindingFlags.Public | BindingFlags.Instance);

            // ButtonControl.wasPressedThisFrame — read off the key instance's own type so this keeps
            // working if the control class is ever moved.
            Type buttonControlType = Type.GetType("UnityEngine.InputSystem.Controls.ButtonControl, Unity.InputSystem");
            _wasPressedThisFrame = buttonControlType?.GetProperty(
                "wasPressedThisFrame", BindingFlags.Public | BindingFlags.Instance);
        }
        
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic(){
            _resolved = false;
            _keyboardCurrent = null;
            _escapeKey = null;
            _backspaceKey = null;
            _wasPressedThisFrame = null;
        }
    }
}
