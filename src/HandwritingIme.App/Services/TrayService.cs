using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using H.NotifyIcon;
using Microsoft.Win32;
using HandwritingIme.Core.Models;

namespace HandwritingIme.App.Services;

/// <summary>
/// 系统托盘（H.NotifyIcon，MIT 许可）。菜单项：显示/隐藏输入板、悬浮球、设置、退出。
///
/// 图标只走 <see cref="TaskbarIcon.Icon"/>（原生 HICON），从不设置 IconSource：
/// 后者的 ImageSource→URI 转换分支会抛 UriFormatException，是托盘空白的根因。
/// DPI / 分辨率变化时按目标像素尺寸重新挑一帧 ICO，避免高 DPI 下发虚。
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly MenuItem _toggleItem;
    private readonly MenuItem _ballItem;
    private readonly MenuItem _updateItem;
    private readonly Dictionary<int, Icon> _icons = new();
    private int _iconSize;
    private IconTone _tone = IconTone.Blue;
    private bool _disposed;

    private TrayService(string hotkeyText, Icon icon)
    {
        _toggleItem = new MenuItem { Header = "显示输入板(_H)" };
        _toggleItem.Click += (_, _) => TogglePadRequested?.Invoke(this, EventArgs.Empty);

        // 纯动作项：文字直接表达"点击后要执行的动作"（隐藏/显示悬浮球）。
        // 不再用 IsCheckable——勾选框与"隐藏悬浮球"这类动词文字语义相反（打勾却表示当前显示），容易读反。
        _ballItem = new MenuItem { Header = "隐藏悬浮球(_B)" };
        _ballItem.Click += (_, _) => ToggleBallRequested?.Invoke(this, EventArgs.Empty);

        var settingsItem = new MenuItem { Header = "设置(_S)..." };
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

        _updateItem = new MenuItem { Header = "软件更新(_U)" };
        _updateItem.Click += (_, _) => UpdateRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new MenuItem { Header = "退出(_X)" };
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        var menu = new ContextMenu();
        menu.Items.Add(_toggleItem);
        menu.Items.Add(_ballItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(_updateItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        _icon = new TaskbarIcon
        {
            ToolTipText = BuildTooltip(hotkeyText),
            ContextMenu = menu,
            Icon = icon,
        };

        _icon.TrayLeftMouseUp += (_, _) => TogglePadRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 创建托盘；图标 / 句柄初始化失败时返回 null 并给出原因，绝不抛出。
    /// 调用方（App）据此静默跳过托盘，热键与悬浮球继续可用。
    /// </summary>
    public static TrayService? TryCreate(string hotkeyText, out string? error, IconTone tone = IconTone.Blue)
    {
        error = null;
        Icon? icon = null;
        TrayService? service = null;

        try
        {
            var size = GetTrayIconSize();
            icon = TrayIconProvider.TryLoad(size, out var iconError, tone);
            if (icon is null)
            {
                error = $"托盘图标加载失败，已跳过托盘（热键 / 悬浮球仍可用）：{iconError}";
                return null;
            }

            service = new TrayService(hotkeyText, icon);
            service._icons[size] = icon;
            service._iconSize = size;
            service._tone = tone;
            icon = null; // 所有权移交给 service

            service._icon.ForceCreate(false);
            SystemEvents.DisplaySettingsChanged += service.OnDisplaySettingsChanged;
            return service;
        }
        catch (Exception ex)
        {
            service?.Dispose();
            icon?.Dispose();
            error = $"托盘初始化失败，已跳过托盘（热键 / 悬浮球仍可用）：{ex.Message}";
            ErrorLog.AppendException("托盘初始化失败", ex);
            return null;
        }
    }

    public event EventHandler? TogglePadRequested;

    public event EventHandler? ToggleBallRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? UpdateRequested;

    public event EventHandler? ExitRequested;

    public void SetPadVisible(bool visible)
    {
        _toggleItem.Header = visible ? "隐藏输入板(_H)" : "显示输入板(_H)";
    }

    public void SetBallVisible(bool visible)
    {
        // 只切文字，不做勾选态：当前显示 -> 提供"隐藏"动作；已隐藏 -> 提供"显示"动作。
        _ballItem.Header = visible ? "隐藏悬浮球(_B)" : "显示悬浮球(_B)";
    }

    public void UpdateHotkeyText(string hotkeyText)
    {
        _icon.ToolTipText = BuildTooltip(hotkeyText);
    }

    /// <summary>下载更新时把进度写进托盘菜单；结束后由调用方恢复默认文案。</summary>
    public void SetUpdateMenuText(string text)
    {
        if (!_disposed)
        {
            _updateItem.Header = text;
        }
    }

    /// <summary>显示 / 隐藏托盘图标；隐藏后仍可用热键与悬浮球。</summary>
    public void SetTrayVisible(bool visible)
    {
        if (_disposed)
        {
            return;
        }

        _icon.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 切换托盘图标配色：清掉旧配色缓存并立即换帧。与悬浮球由同一 <see cref="IconTone"/> 驱动。
    /// </summary>
    public void SetIconTone(IconTone tone)
    {
        if (_disposed || tone == _tone)
        {
            return;
        }

        _tone = tone;
        // 缓存按尺寸索引，配色切换后必须清空，否则会拿到旧配色的图标。
        foreach (var cached in _icons.Values)
        {
            cached.Dispose();
        }
        _icons.Clear();

        var size = GetTrayIconSize();
        var icon = TrayIconProvider.TryLoad(size, out var error, tone);
        if (icon is null)
        {
            ErrorLog.AppendLine($"切换托盘图标配色到 {tone} 失败：{error}");
            return;
        }

        _icon.Icon = icon;
        _icons[size] = icon;
        _iconSize = size;
    }

    /// <summary>把重要提示放到托盘 tooltip，避免弹窗抢焦点。</summary>
    public void ShowStatus(string message)
    {
        _icon.ToolTipText = message;
    }

    /// <summary>分辨率 / DPI 变化后按新尺寸换一帧（托盘图标是固定的 16 DIP 槽位）。</summary>
    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        try
        {
            var dispatcher = _icon.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                RefreshIconForCurrentDpi();
            }
            else
            {
                dispatcher.BeginInvoke(new Action(RefreshIconForCurrentDpi));
            }
        }
        catch (Exception ex)
        {
            ErrorLog.AppendException("响应显示设置变化失败", ex);
        }
    }

    private void RefreshIconForCurrentDpi()
    {
        if (_disposed)
        {
            return;
        }

        var size = GetTrayIconSize();
        if (size == _iconSize)
        {
            return;
        }

        var icon = GetOrCreateIcon(size);
        if (icon is null)
        {
            return;
        }

        _icon.Icon = icon;
        _iconSize = size;
    }

    private Icon? GetOrCreateIcon(int size)
    {
        if (_icons.TryGetValue(size, out var cached))
        {
            return cached;
        }

        var icon = TrayIconProvider.TryLoad(size, out var error, _tone);
        if (icon is null)
        {
            ErrorLog.AppendLine($"切换托盘图标到 {size}px 失败：{error}");
            return null;
        }

        _icons[size] = icon;
        return icon;
    }

    /// <summary>托盘槽位是 16 DIP；按系统 DPI 取 16 / 20 / 24 / 28 / 32 像素。</summary>
    private static int GetTrayIconSize()
    {
        try
        {
            var dpi = GetDpiForSystem();
            var pixels = (int)Math.Round(16 * dpi / 96.0);
            return NmCompat.Clamp((pixels + 2) / 4 * 4, 16, 32);
        }
        catch (Exception)
        {
            // 极老系统或 P/Invoke 失败：16 像素总能显示。
            return 16;
        }
    }

    private static string BuildTooltip(string hotkeyText) => $"轻格手写 LitheTouch（{hotkeyText} 呼出）";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        }
        catch (Exception)
        {
            // 退出路径忽略。
        }

        try
        {
            _icon.Dispose();
        }
        catch (Exception)
        {
            // 退出路径忽略。
        }

        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }

        _icons.Clear();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
