using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace LLMUsageBar.Module;

/// <summary>
/// 윈도우 알림(토스트/풍선) 표시와 효과음 재생을 담당합니다.
/// </summary>
public sealed class ResetNotificationService : IDisposable {
    const uint NimAdd = 0x00000000;
    const uint NimModify = 0x00000001;
    const uint NimDelete = 0x00000002;

    const uint NifIcon = 0x00000002;
    const uint NifTip = 0x00000004;
    const uint NifInfo = 0x00000010;

    const uint NiifInfo = 0x00000001;
    const uint NiifNoSound = 0x00000010;

    const uint SndAsync = 0x0001;
    const uint SndNoDefault = 0x0002;
    const uint SndMemory = 0x0004;

    const uint NotifyIconId = 1001;
    static readonly Uri SoundResourceUri = new("pack://application:,,,/Assets/reset-notification.mp3");

    readonly DispatcherTimer _cleanupIconTimer = new() { Interval = TimeSpan.FromSeconds(12) };
    nint _iconWindowHandle;
    nint _appIconHandle;
    bool _ownsAppIcon;
    bool _iconAdded;
    byte[]? _soundBytes;
    GCHandle _pinnedSoundHandle;
    bool _disposed;

    public ResetNotificationService() {
        _cleanupIconTimer.Tick += (_, _) => RemoveTrayIcon();
    }

    /// <summary>
    /// 윈도우 알림을 표시하고 내장된 효과음을 재생합니다.
    /// </summary>
    public void ShowHourlyResetNotification(string providerName) {
        if (_disposed) return;

        string title = "LLM Usage Bar";
        string body = $"{providerName} hourly 사용량이 초기화되었습니다.";

        ShowWindowsNotification(title, body);
        PlayNotificationSound();
    }

    void ShowWindowsNotification(string title, string message) {
        nint hwnd = GetWindowHandle();
        if (hwnd == 0) return;

        nint icon = EnsureAppIcon();
        _iconWindowHandle = hwnd;

        var data = new NotifyIconData {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = hwnd,
            uID = NotifyIconId,
            uFlags = NifIcon | NifTip | NifInfo,
            hIcon = icon,
            szTip = "LLM Usage Bar",
            szInfoTitle = title,
            szInfo = message,
            dwInfoFlags = NiifInfo | NiifNoSound,
            uTimeoutOrVersion = 10000
        };

        if (!_iconAdded) {
            var addData = new NotifyIconData {
                cbSize = Marshal.SizeOf<NotifyIconData>(),
                hWnd = hwnd,
                uID = NotifyIconId,
                uFlags = NifIcon | NifTip,
                hIcon = icon,
                szTip = "LLM Usage Bar"
            };
            _iconAdded = Shell_NotifyIcon(NimAdd, ref addData);
        }

        if (_iconAdded) {
            Shell_NotifyIcon(NimModify, ref data);
            _cleanupIconTimer.Stop();
            _cleanupIconTimer.Start();
        }
    }

    void PlayNotificationSound() {
        try {
            if (!_pinnedSoundHandle.IsAllocated) {
                var resourceStream = Application.GetResourceStream(SoundResourceUri)?.Stream;
                if (resourceStream is null) return;

                using (resourceStream)
                using (var memoryStream = new MemoryStream()) {
                    resourceStream.CopyTo(memoryStream);
                    _soundBytes = memoryStream.ToArray();
                }

                if (_soundBytes.Length == 0) return;
                _pinnedSoundHandle = GCHandle.Alloc(_soundBytes, GCHandleType.Pinned);
            }

            PlaySound(_pinnedSoundHandle.AddrOfPinnedObject(), 0, SndMemory | SndAsync | SndNoDefault);
        } catch {
            // 오디오 장치가 없거나 재생에 실패해도 앱 동작을 방해하지 않습니다.
        }
    }

    static nint GetWindowHandle() {
        Window? mainWindow = Application.Current?.MainWindow;
        return mainWindow is null ? 0 : new WindowInteropHelper(mainWindow).Handle;
    }

    nint EnsureAppIcon() {
        if (_appIconHandle != 0) return _appIconHandle;

        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath)) {
            ushort iconIndex = 0;
            StringBuilder pathBuffer = new(exePath, Math.Max(260, exePath.Length + 1));
            nint extracted = ExtractAssociatedIcon(0, pathBuffer, ref iconIndex);
            if (extracted != 0) {
                _appIconHandle = extracted;
                _ownsAppIcon = true;
                return _appIconHandle;
            }
        }

        _appIconHandle = LoadIcon(0, 32512);
        _ownsAppIcon = false;
        return _appIconHandle;
    }

    void RemoveTrayIcon() {
        _cleanupIconTimer.Stop();
        if (!_iconAdded || _iconWindowHandle == 0) return;

        var data = new NotifyIconData {
            cbSize = Marshal.SizeOf<NotifyIconData>(),
            hWnd = _iconWindowHandle,
            uID = NotifyIconId
        };
        Shell_NotifyIcon(NimDelete, ref data);
        _iconAdded = false;
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;

        RemoveTrayIcon();
        PlaySound(0, 0, 0);

        if (_pinnedSoundHandle.IsAllocated) {
            _pinnedSoundHandle.Free();
        }
        _soundBytes = null;

        if (_ownsAppIcon && _appIconHandle != 0) {
            DestroyIcon(_appIconHandle);
            _appIconHandle = 0;
            _ownsAppIcon = false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NotifyIconData {
        public int cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern nint ExtractAssociatedIcon(nint hInst, StringBuilder lpIconPath, ref ushort lpiIcon);

    [DllImport("user32.dll")]
    static extern nint LoadIcon(nint hInstance, nint lpIconName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyIcon(nint hIcon);

    [DllImport("winmm.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PlaySound(nint pszSound, nint hmod, uint fdwSound);
}
