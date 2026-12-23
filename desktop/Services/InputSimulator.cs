using System.Runtime.InteropServices;

namespace PhoneRemote.Desktop.Services;

public sealed class InputSimulator
{
    private readonly object _lock = new();
    private double _remX;
    private double _remY;
    private bool _altTabActive;
    private readonly HashSet<ushort> _heldKeys = new();
    private bool _leftButtonDown;
    private bool _rightButtonDown;
    private bool _middleButtonDown;

    public void MoveRelative(double dx, double dy, double sensitivity, double acceleration)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return;

        lock (_lock)
        {
            double speed = Math.Sqrt(dx * dx + dy * dy);
            double accelFactor = acceleration > 1.0 && speed > 1.0
                ? Math.Pow(Math.Min(speed, 40.0) / 6.0 + 1.0, acceleration - 1.0)
                : 1.0;

            double scaledX = dx * sensitivity * accelFactor + _remX;
            double scaledY = dy * sensitivity * accelFactor + _remY;

            int moveX = (int)Math.Truncate(scaledX);
            int moveY = (int)Math.Truncate(scaledY);
            _remX = scaledX - moveX;
            _remY = scaledY - moveY;

            if (moveX == 0 && moveY == 0) return;

            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = moveX,
                        dy = moveY,
                        dwFlags = MOUSEEVENTF_MOVE
                    }
                }
            };
            SendInputs(input);
        }
    }

    public void MouseButton(string button, string action)
    {
        lock (_lock)
        {
            uint downFlag, upFlag;
            switch (button.ToLowerInvariant())
            {
                case "left":
                    downFlag = MOUSEEVENTF_LEFTDOWN;
                    upFlag = MOUSEEVENTF_LEFTUP;
                    break;
                case "right":
                    downFlag = MOUSEEVENTF_RIGHTDOWN;
                    upFlag = MOUSEEVENTF_RIGHTUP;
                    break;
                case "middle":
                    downFlag = MOUSEEVENTF_MIDDLEDOWN;
                    upFlag = MOUSEEVENTF_MIDDLEUP;
                    break;
                default:
                    return;
            }

            switch (action.ToLowerInvariant())
            {
                case "down":
                    SetButtonHeld(button, true);
                    SendMouseFlag(downFlag);
                    break;
                case "up":
                    SetButtonHeld(button, false);
                    SendMouseFlag(upFlag);
                    break;
                case "click":
                    SendInputs(
                        CreateMouseFlagInput(downFlag),
                        CreateMouseFlagInput(upFlag));
                    break;
            }
        }
    }

    public void Scroll(double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return;

        lock (_lock)
        {
            int wheelY = (int)Math.Round(Math.Clamp(dy, -2400, 2400));
            int wheelX = (int)Math.Round(Math.Clamp(dx, -2400, 2400));

            if (wheelY != 0)
            {
                SendInputs(new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            mouseData = unchecked((uint)wheelY),
                            dwFlags = MOUSEEVENTF_WHEEL
                        }
                    }
                });
            }

            if (wheelX != 0)
            {
                SendInputs(new INPUT
                {
                    type = INPUT_MOUSE,
                    U = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            mouseData = unchecked((uint)wheelX),
                            dwFlags = MOUSEEVENTF_HWHEEL
                        }
                    }
                });
            }
        }
    }

    public void SendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (text.Length > 2048) text = text[..2048];

        lock (_lock)
        {
            var inputs = new List<INPUT>(text.Length * 2);
            foreach (char ch in text)
            {
                if (ch == '\r') continue;
                if (ch == '\n')
                {
                    inputs.Add(CreateKeyInput(0x0D, false, false));
                    inputs.Add(CreateKeyInput(0x0D, true, false));
                    continue;
                }
                if (ch == '\t')
                {
                    inputs.Add(CreateKeyInput(0x09, false, false));
                    inputs.Add(CreateKeyInput(0x09, true, false));
                    continue;
                }

                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = 0,
                            wScan = ch,
                            dwFlags = KEYEVENTF_UNICODE
                        }
                    }
                });
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = 0,
                            wScan = ch,
                            dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP
                        }
                    }
                });
            }

            if (inputs.Count > 0)
            {
                SendInputs(inputs.ToArray());
            }
        }
    }

    public void SendBackspace(int count)
    {
        count = Math.Clamp(count, 1, 64);
        lock (_lock)
        {
            var inputs = new INPUT[count * 2];
            for (int i = 0; i < count; i++)
            {
                inputs[i * 2] = CreateKeyInput(0x08, false, false);
                inputs[i * 2 + 1] = CreateKeyInput(0x08, true, false);
            }
            SendInputs(inputs);
        }
    }

    public void SendKey(string keyName, string action)
    {
        if (!TryMapVirtualKey(keyName, out ushort vk, out bool extended)) return;

        lock (_lock)
        {
            switch (action.ToLowerInvariant())
            {
                case "down":
                    _heldKeys.Add(vk);
                    SendInputs(CreateKeyInput(vk, false, extended));
                    break;
                case "up":
                    _heldKeys.Remove(vk);
                    SendInputs(CreateKeyInput(vk, true, extended));
                    break;
                case "tap":
                default:
                    SendInputs(
                        CreateKeyInput(vk, false, extended),
                        CreateKeyInput(vk, true, extended));
                    break;
            }
        }
    }

    public void ExecuteSystemCommand(string cmd)
    {
        lock (_lock)
        {
            switch (cmd.ToLowerInvariant())
            {
                case "vol_up":
                    TapVk(0xAF, true);
                    break;
                case "vol_down":
                    TapVk(0xAE, true);
                    break;
                case "vol_mute":
                    TapVk(0xAD, true);
                    break;
                case "media_play":
                    TapVk(0xB3, true);
                    break;
                case "media_next":
                    TapVk(0xB0, true);
                    break;
                case "media_prev":
                    TapVk(0xB1, true);
                    break;
                case "lock":
                    ReleaseAllModifiersUnlocked();
                    LockWorkStation();
                    break;
                case "alttab_tap":
                    SendInputs(
                        CreateKeyInput(0x12, false, false),
                        CreateKeyInput(0x09, false, false),
                        CreateKeyInput(0x09, true, false),
                        CreateKeyInput(0x12, true, false));
                    break;
                case "wintab":
                    SendInputs(
                        CreateKeyInput(0x5B, false, true),
                        CreateKeyInput(0x09, false, false),
                        CreateKeyInput(0x09, true, false),
                        CreateKeyInput(0x5B, true, true));
                    break;
                case "alttab_start":
                    if (!_altTabActive)
                    {
                        _altTabActive = true;
                        _heldKeys.Add(0x12);
                        SendInputs(
                            CreateKeyInput(0x12, false, false),
                            CreateKeyInput(0x09, false, false),
                            CreateKeyInput(0x09, true, false));
                    }
                    break;
                case "alttab_next":
                    if (!_altTabActive)
                    {
                        _altTabActive = true;
                        _heldKeys.Add(0x12);
                        SendInputs(CreateKeyInput(0x12, false, false));
                    }
                    TapVk(0x09, false);
                    break;
                case "alttab_prev":
                    if (!_altTabActive)
                    {
                        _altTabActive = true;
                        _heldKeys.Add(0x12);
                        SendInputs(CreateKeyInput(0x12, false, false));
                    }
                    SendInputs(
                        CreateKeyInput(0x10, false, false),
                        CreateKeyInput(0x09, false, false),
                        CreateKeyInput(0x09, true, false),
                        CreateKeyInput(0x10, true, false));
                    break;
                case "alttab_end":
                    if (_altTabActive)
                    {
                        _altTabActive = false;
                        _heldKeys.Remove(0x12);
                        SendInputs(CreateKeyInput(0x12, true, false));
                    }
                    break;
            }
        }
    }

    public void ReleaseAllModifiers()
    {
        lock (_lock)
        {
            ReleaseAllModifiersUnlocked();
        }
    }

    private void ReleaseAllModifiersUnlocked()
    {
        var inputs = new List<INPUT>();
        if (_altTabActive)
        {
            _altTabActive = false;
            _heldKeys.Add(0x12);
        }

        foreach (ushort vk in _heldKeys)
        {
            inputs.Add(CreateKeyInput(vk, true, IsExtendedKey(vk)));
        }
        _heldKeys.Clear();

        if (_leftButtonDown)
        {
            _leftButtonDown = false;
            inputs.Add(CreateMouseFlagInput(MOUSEEVENTF_LEFTUP));
        }
        if (_rightButtonDown)
        {
            _rightButtonDown = false;
            inputs.Add(CreateMouseFlagInput(MOUSEEVENTF_RIGHTUP));
        }
        if (_middleButtonDown)
        {
            _middleButtonDown = false;
            inputs.Add(CreateMouseFlagInput(MOUSEEVENTF_MIDDLEUP));
        }

        if (inputs.Count > 0)
        {
            SendInputs(inputs.ToArray());
        }
    }

    private void SetButtonHeld(string button, bool held)
    {
        switch (button.ToLowerInvariant())
        {
            case "left": _leftButtonDown = held; break;
            case "right": _rightButtonDown = held; break;
            case "middle": _middleButtonDown = held; break;
        }
    }

    private void TapVk(ushort vk, bool extended) =>
        SendInputs(CreateKeyInput(vk, false, extended), CreateKeyInput(vk, true, extended));

    private static INPUT CreateMouseFlagInput(uint flag) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flag } }
    };

    private static void SendMouseFlag(uint flag) => SendInputs(CreateMouseFlagInput(flag));

    private static INPUT CreateKeyInput(ushort vk, bool keyUp, bool extended)
    {
        uint flags = 0;
        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKey(vk, 0),
                    dwFlags = flags
                }
            }
        };
    }

    private static void SendInputs(params INPUT[] inputs)
    {
        if (inputs.Length == 0) return;
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static bool IsExtendedKey(ushort vk) =>
        vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5C;

    public static bool TryMapVirtualKey(string keyName, out ushort vk, out bool extended)
    {
        extended = false;
        vk = 0;
        if (string.IsNullOrWhiteSpace(keyName)) return false;

        string k = keyName.Trim().ToUpperInvariant();
        switch (k)
        {
            case "BACKSPACE": vk = 0x08; return true;
            case "TAB": vk = 0x09; return true;
            case "ENTER": case "RETURN": vk = 0x0D; return true;
            case "SHIFT": vk = 0x10; return true;
            case "CTRL": case "CONTROL": vk = 0x11; return true;
            case "ALT": vk = 0x12; return true;
            case "CAPSLOCK": vk = 0x14; return true;
            case "ESC": case "ESCAPE": vk = 0x1B; return true;
            case "SPACE": vk = 0x20; return true;
            case "PGUP": case "PAGEUP": vk = 0x21; extended = true; return true;
            case "PGDN": case "PAGEDOWN": vk = 0x22; extended = true; return true;
            case "END": vk = 0x23; extended = true; return true;
            case "HOME": vk = 0x24; extended = true; return true;
            case "LEFT": vk = 0x25; extended = true; return true;
            case "UP": vk = 0x26; extended = true; return true;
            case "RIGHT": vk = 0x27; extended = true; return true;
            case "DOWN": vk = 0x28; extended = true; return true;
            case "INSERT": vk = 0x2D; extended = true; return true;
            case "DELETE": case "DEL": vk = 0x2E; extended = true; return true;
            case "WIN": case "META": case "LWIN": vk = 0x5B; extended = true; return true;
            case "PRTSC": vk = 0x2C; extended = true; return true;
            case "F1": vk = 0x70; return true;
            case "F2": vk = 0x71; return true;
            case "F3": vk = 0x72; return true;
            case "F4": vk = 0x73; return true;
            case "F5": vk = 0x74; return true;
            case "F6": vk = 0x75; return true;
            case "F7": vk = 0x76; return true;
            case "F8": vk = 0x77; return true;
            case "F9": vk = 0x78; return true;
            case "F10": vk = 0x79; return true;
            case "F11": vk = 0x7A; return true;
            case "F12": vk = 0x7B; return true;
        }

        if (k.Length == 1)
        {
            char c = k[0];
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = c;
                return true;
            }
        }

        return false;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x01000;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern bool LockWorkStation();
}
