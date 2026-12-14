using System.Buffers;
using System.Buffers.Binary;
using HongChuangLink.Host;
using Microsoft.UI.Xaml;

namespace HongChuangLink.App;

/// <summary>
/// 投屏联动的分部实现：把诊断宿主的四个投屏事件与独立投屏窗口自动接通。
/// </summary>
public sealed partial class MainWindow
{
    private void AttachScreenShareHandlers()
    {
        _diagnostics.ScreenSessionStarted += OnScreenSessionStarted;
        _diagnostics.ScreenFrameReceived += OnScreenFrameReceived;
        _diagnostics.ScreenPrivacyChanged += OnScreenPrivacyChanged;
        _diagnostics.ScreenSessionStopped += OnScreenSessionStopped;
    }

    private void DetachScreenShareHandlers()
    {
        _diagnostics.ScreenSessionStarted -= OnScreenSessionStarted;
        _diagnostics.ScreenFrameReceived -= OnScreenFrameReceived;
        _diagnostics.ScreenPrivacyChanged -= OnScreenPrivacyChanged;
        _diagnostics.ScreenSessionStopped -= OnScreenSessionStopped;
    }

    private void OnOpenScreenShareWindowClick(object sender, RoutedEventArgs e)
    {
        var devName = _diagnostics.IsRunning && _diagnostics.Pairing is { IsPaired: true }
            ? "已配对鸿蒙手机"
            : "待连接鸿蒙手机";
        EnsureScreenShareWindow(devName)?.Activate();
    }

    private ScreenShareWindow EnsureScreenShareWindow(string deviceName)
    {
        if (_screenShareWindow is null)
        {
            _screenShareWindow = new ScreenShareWindow(deviceName, OnScreenShareStopCommanded);
        }

        return _screenShareWindow;
    }

    /// <summary>
    /// 投屏窗口内部触发停止（点击「结束共享」或关闭窗口）时的回调：异步停止宿主会话并释放窗口引用。
    /// </summary>
    private void OnScreenShareStopCommanded(string reason)
    {
        _ = _diagnostics.StopScreenShareAsync(reason);
        DispatcherQueue.TryEnqueue(() =>
        {
            _screenShareWindow = null;
            ScenarioBannerText.Text = $"投屏会话已结束：{ScreenShareWindow.DescribeStopReason(reason)}（画面已清空）。";
        });
    }

    private void OnScreenSessionStarted(ScreenSessionMetadata metadata)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var deviceName = string.IsNullOrWhiteSpace(metadata.DeviceName)
                ? "已配对鸿蒙手机"
                : metadata.DeviceName;
            var window = EnsureScreenShareWindow(deviceName);
            window.BeginSession(deviceName, metadata.DisplayWidth, metadata.DisplayHeight);
            window.Activate();
        });
    }

    private void OnScreenFrameReceived(ScreenInboundPacket packet)
    {
        var window = _screenShareWindow;
        if (window is not null)
        {
            // 窗口接管缓冲所有权；未命中时本方法负责归还并回空 ACK。
            window.EnqueueMediaPacket(packet);
            return;
        }

        // 投屏窗口不存在：归还租用缓冲并回发 dropped ACK，保持手机侧反馈闭环。
        uint seq = packet.Length >= 8 ? BinaryPrimitives.ReadUInt32BigEndian(packet.Buffer.AsSpan(4, 4)) : 0;
        ArrayPool<byte>.Shared.Return(packet.Buffer);
        _ = packet.SendAckAsync(seq, packet.RecvUnixUs, 0, 0, true);
    }

    private void OnScreenPrivacyChanged(string deviceId, bool masked)
    {
        DispatcherQueue.TryEnqueue(() => _screenShareWindow?.SetPrivacyMasked(masked));
    }

    private void OnScreenSessionStopped(string deviceId, string reason)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _screenShareWindow?.HandleRemoteStopped(reason);
            ScenarioBannerText.Text = $"投屏会话已结束：{ScreenShareWindow.DescribeStopReason(reason)}（画面已清空）。";
        });
    }
}
