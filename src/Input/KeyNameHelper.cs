using System;
using System.Runtime.InteropServices;
using System.Text;
using PushToTalkMic.Core;

namespace PushToTalkMic.Input
{
    public static class KeyNameHelper
    {
        public const int MouseButtonX1 = 1;
        public const int MouseButtonX2 = 2;
        public const int MouseButtonMiddle = 3;

        public const int VkShift = 0x10;
        public const int VkControl = 0x11;
        public const int VkMenu = 0x12;
        public const int VkEscape = 0x1B;
        public const int VkLShift = 0xA0;
        public const int VkRShift = 0xA1;
        public const int VkLControl = 0xA2;
        public const int VkRControl = 0xA3;
        public const int VkLMenu = 0xA4;
        public const int VkRMenu = 0xA5;

        private const uint MapVkToVsc = 0x00;
        private const uint MapVscToVkEx = 0x03;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetKeyNameTextW(int lParam, StringBuilder lpString, int nSize);

        public static bool IsSupportedBinding(InputBindingKind kind, int code)
        {
            if (kind == InputBindingKind.Mouse)
            {
                return code == MouseButtonX1 || code == MouseButtonX2 || code == MouseButtonMiddle;
            }

            if (kind == InputBindingKind.Keyboard)
            {
                if (code < 0x01 || code > 0xFE)
                {
                    return false;
                }

                // Disallow mouse virtual key codes on keyboard binding kind (LBUTTON/RBUTTON/MBUTTON/XBUTTON1/XBUTTON2).
                if (code == 0x01 || code == 0x02 || code == 0x04 || code == 0x05 || code == 0x06)
                {
                    return false;
                }

                return true;
            }

            return false;
        }

        public static int NormalizeVirtualKey(int virtualKeyCode)
        {
            switch (virtualKeyCode)
            {
                case VkShift:
                    return VkLShift;
                case VkControl:
                    return VkLControl;
                case VkMenu:
                    return VkLMenu;
                default:
                    return virtualKeyCode;
            }
        }

        public static int NormalizeVirtualKey(int virtualKeyCode, int scanCode, bool isExtended)
        {
            if (virtualKeyCode == VkShift)
            {
                if (scanCode > 0)
                {
                    uint mapped = MapVirtualKeyW((uint)scanCode, MapVscToVkEx);
                    if (mapped == VkLShift || mapped == VkRShift)
                    {
                        return (int)mapped;
                    }
                }
                return scanCode == 0x36 ? VkRShift : VkLShift;
            }

            if (virtualKeyCode == VkControl)
            {
                return isExtended ? VkRControl : VkLControl;
            }

            if (virtualKeyCode == VkMenu)
            {
                return isExtended ? VkRMenu : VkLMenu;
            }

            return virtualKeyCode;
        }

        public static string GetDisplayName(InputBinding binding)
        {
            if (binding == null)
            {
                return "未绑定";
            }

            return GetDisplayName(binding.Kind, binding.Code);
        }

        public static string GetDisplayName(InputBindingKind kind, int code)
        {
            if (kind == InputBindingKind.Mouse)
            {
                return GetMouseButtonName(code);
            }

            return GetKeyboardKeyName(code);
        }

        public static string GetMouseButtonName(int mouseButtonCode)
        {
            switch (mouseButtonCode)
            {
                case MouseButtonX1:
                    return "鼠标侧键 1 (Mouse4)";
                case MouseButtonX2:
                    return "鼠标侧键 2 (Mouse5)";
                case MouseButtonMiddle:
                    return "鼠标中键 (Middle)";
                default:
                    return string.Format("鼠标键 ({0})", mouseButtonCode);
            }
        }

        public static string GetKeyboardKeyName(int virtualKeyCode)
        {
            int vk = NormalizeVirtualKey(virtualKeyCode);

            if (vk >= 0x30 && vk <= 0x39)
            {
                return ((char)vk).ToString();
            }

            if (vk >= 0x41 && vk <= 0x5A)
            {
                return ((char)vk).ToString();
            }

            if (vk >= 0x60 && vk <= 0x69)
            {
                return string.Format("小键盘 {0}", vk - 0x60);
            }

            if (vk >= 0x70 && vk <= 0x87)
            {
                return string.Format("F{0}", vk - 0x70 + 1);
            }

            switch (vk)
            {
                case 0x03:
                    return "Break (Ctrl+Pause)";
                case 0x08:
                    return "退格 (Backspace)";
                case 0x09:
                    return "Tab";
                case 0x0C:
                    return "Clear";
                case 0x0D:
                    return "回车 (Enter)";
                case 0x13:
                    return "Pause";
                case 0x14:
                    return "Caps Lock";
                case 0x1B:
                    return "Esc";
                case 0x20:
                    return "空格 (Space)";
                case 0x21:
                    return "Page Up";
                case 0x22:
                    return "Page Down";
                case 0x23:
                    return "End";
                case 0x24:
                    return "Home";
                case 0x25:
                    return "方向键 左 (Left)";
                case 0x26:
                    return "方向键 上 (Up)";
                case 0x27:
                    return "方向键 右 (Right)";
                case 0x28:
                    return "方向键 下 (Down)";
                case 0x2C:
                    return "Print Screen";
                case 0x2D:
                    return "Insert";
                case 0x2E:
                    return "Delete";
                case 0x5B:
                    return "左 Win";
                case 0x5C:
                    return "右 Win";
                case 0x5D:
                    return "菜单键 (Apps)";
                case 0x6A:
                    return "小键盘 *";
                case 0x6B:
                    return "小键盘 +";
                case 0x6C:
                    return "小键盘分隔符";
                case 0x6D:
                    return "小键盘 -";
                case 0x6E:
                    return "小键盘 .";
                case 0x6F:
                    return "小键盘 /";
                case 0x90:
                    return "Num Lock";
                case 0x91:
                    return "Scroll Lock";
                case VkLShift:
                    return "左 Shift";
                case VkRShift:
                    return "右 Shift";
                case VkLControl:
                    return "左 Ctrl";
                case VkRControl:
                    return "右 Ctrl";
                case VkLMenu:
                    return "左 Alt";
                case VkRMenu:
                    return "右 Alt";
                case 0xA6:
                    return "浏览器后退";
                case 0xA7:
                    return "浏览器前进";
                case 0xA8:
                    return "浏览器刷新";
                case 0xA9:
                    return "浏览器停止";
                case 0xAA:
                    return "浏览器搜索";
                case 0xAB:
                    return "浏览器收藏夹";
                case 0xAC:
                    return "浏览器主页";
                case 0xAD:
                    return "静音键";
                case 0xAE:
                    return "音量减";
                case 0xAF:
                    return "音量加";
                case 0xB0:
                    return "下一曲";
                case 0xB1:
                    return "上一曲";
                case 0xB2:
                    return "媒体停止";
                case 0xB3:
                    return "播放/暂停";
                case 0xBA:
                    return "; / :";
                case 0xBB:
                    return "= / +";
                case 0xBC:
                    return ", / <";
                case 0xBD:
                    return "- / _";
                case 0xBE:
                    return ". / >";
                case 0xBF:
                    return "/ / ?";
                case 0xC0:
                    return "` / ~";
                case 0xDB:
                    return "[ / {";
                case 0xDC:
                    return "\\ / |";
                case 0xDD:
                    return "] / }";
                case 0xDE:
                    return "' / \"";
                case 0xDF:
                    return "OEM 8";
                case 0xE2:
                    return "OEM 102 (< / >)";
            }

            string osKeyName = TryGetOsKeyName(vk);
            if (!string.IsNullOrEmpty(osKeyName))
            {
                return osKeyName;
            }

            return string.Format("按键 0x{0:X2}", vk);
        }

        private static string TryGetOsKeyName(int vk)
        {
            if (vk < 0x01 || vk > 0xFE)
            {
                return null;
            }

            uint scanCode = MapVirtualKeyW((uint)vk, MapVkToVsc);
            if (scanCode == 0)
            {
                return null;
            }

            int lParam = (int)(scanCode << 16);
            if (IsExtendedVirtualKey(vk))
            {
                lParam |= (1 << 24);
            }

            StringBuilder buffer = new StringBuilder(64);
            int length = GetKeyNameTextW(lParam, buffer, buffer.Capacity);
            if (length > 0)
            {
                string name = buffer.ToString().Trim();
                if (name.Length > 0)
                {
                    return name;
                }
            }

            return null;
        }

        private static bool IsExtendedVirtualKey(int vk)
        {
            switch (vk)
            {
                case 0x21: // Page Up
                case 0x22: // Page Down
                case 0x23: // End
                case 0x24: // Home
                case 0x25: // Left
                case 0x26: // Up
                case 0x27: // Right
                case 0x28: // Down
                case 0x2C: // Print Screen
                case 0x2D: // Insert
                case 0x2E: // Delete
                case 0x5B: // LWin
                case 0x5C: // RWin
                case 0x5D: // Apps
                case 0x6F: // Numpad Divide
                case 0x90: // Num Lock
                case VkRControl:
                case VkRMenu:
                    return true;
                default:
                    return false;
            }
        }
    }
}
