# 阶段 P1 鸿蒙真机原生录屏硬编与后台长时任务可行性预研报告

## 1. 预研目标与验收门槛

在大赛架构设计评审中，以下两项系统级能力被列为必须在主线协议冻结前通过实体鸿蒙真机实测的技术风险点：

1. **M3 / G4 原生无声屏幕共享与硬件编码管线**：
   - 验证 C++17 NAPI 模块能否通过 `OH_AVScreenCapture` + `OHNativeWindow` Surface 直通 `OH_VideoEncoder`（H.264/AVC 硬件编码器）稳定输出合法的 Annex B 码流；
   - 探测真机硬件编码器是否支持 `VIDEO_ENCODER_TEMPORAL_SCALABILITY`（TSVC 时域分层编码）；
   - 验证应用切退桌面后台持续 20 秒期间，配合 `audioRecording` 长时任务与内录参数配置能否保持持续采集编码不中断；
   - 验证产出的 Annex B `.h264` 裸流能否被 Windows `.NET 10` Media Foundation `CLSID_CMSH264DecoderMFT` 逐帧正常解码且画面无黑屏、无行跨度撕裂。
2. **G6 后台传输长时任务保活能力**：
   - 验证在 HarmonyOS API 26 真机上，未申请长时任务时退后台的系统冻结时间基线，以及申请 `BackgroundMode.DATA_TRANSFER` 并持续刷新进度通知后，退后台 15 秒内的定时器与执行线程是否被系统冻结。

---

## 2. 测试环境

| 项目 | 参数 |
| --- | --- |
| 鸿蒙实体真机 | HUAWEI nova 14 Ultra（型号 `MRT-AL10`），HarmonyOS API Version `26`，`arm64-v8a` |
| 鸿蒙工程编译环境 | DevEco Studio SDK（`targetSdkVersion: "6.1.1(24)"`），CMake + Ninja C++17 NDK，`hvigorw assembleHap` |
| Windows 解码验证环境 | Windows 11 x64，`.NET 10.0`，Windows Media Foundation `CLSID_CMSH264DecoderMFT` |
| 关联源码 | `harmonyos/entry/src/main/cpp/screen_spike_napi.cpp`、`harmonyos/entry/src/main/ets/diagnostics/P1SpikePanel.ets`、`windows/HongChuangLink.Media/MediaFoundationH264.cs` |

---

## 3. 预研一：原生无声录屏 H.264 硬编与退后台保活实测

### 3.1 硬件编码器与 TSVC 时域分层能力探测

在 `MRT-AL10` 真机上调用 `libhcl_screen_spike.so` 的 `probeEncoderCapabilities()`（内部调用 `OH_AVCodec_GetCapability(OH_AVCODEC_MIMETYPE_VIDEO_AVC, true)` 与 `OH_AVCapability_IsFeatureSupported(cap, VIDEO_ENCODER_TEMPORAL_SCALABILITY)`），真机实测返回：

```json
{
  "codecName": "OMX.hisi.video.encoder.avc",
  "hardware": true,
  "tsvcSupported": true
}
```

**结论**：真机搭载的海思硬件 AVC 编码器 `OMX.hisi.video.encoder.avc` **原生支持 `VIDEO_ENCODER_TEMPORAL_SCALABILITY`（TSVC 时域分层）**。阶段 P4（G4/M3）可直接采用主方案：开启硬件 TSVC 输出 L0 基础层与 L1 增强层，在网络拥塞（在途未确认帧达到软上限）时优先无状态丢弃 L1 非参考帧，避免解码花屏与频繁请求 IDR 带来的码率尖峰；对不支持 TSVC 的其他设备保留动态降码率 + P 帧尾部截断回退路径。

### 3.2 `AVScreenCapture` → Surface → `OH_VideoEncoder` 退后台 20 秒实测

按照 NDK 生命周期规范完成如下管线编排：

1. `OH_VideoEncoder_CreateByMime(OH_AVCODEC_MIMETYPE_VIDEO_AVC)` 注册异步输出回调（内嵌 `OH_HiTrace_StartTrace("HclSpikeEncodeOut")` 打点），配置 `720×1280`、`AV_PIXEL_FORMAT_SURFACE_FORMAT`、`30.0 fps`、`BITRATE_MODE_VBR`、`4,000,000 bps`、`I_FRAME_INTERVAL = 2000 ms`；
2. 严格在 `OH_VideoEncoder_Configure` **之后**、`OH_VideoEncoder_Prepare` **之前**调用 `OH_VideoEncoder_GetSurface(encoder, &window)` 获取生产者 `OHNativeWindow*`，随后 `Prepare` 并 `Start`；
3. 开启 `backgroundTaskManager.startBackgroundRunning(context, BackgroundMode.AUDIO_RECORDING, wantAgent)`；
4. 创建 `OH_AVScreenCapture`，配置 `OH_CAPTURE_HOME_SCREEN`、`OH_ORIGINAL_STREAM`、`videoCapInfo`（`720×1280`，`OH_VIDEO_SOURCE_SURFACE_RGBA`）以及 `audioInfo.innerCapInfo`（`48000 Hz`、双声道、`OH_ALL_PLAYBACK`，满足内录保活配置约束，但不把音频帧送入网络或磁盘），同时显式调用 `OH_AVScreenCapture_SetMicrophoneEnabled(capture, false)` 禁用麦克风，开启 `SetCanvasRotation(capture, true)`，最后调用 `OH_AVScreenCapture_StartScreenCaptureWithSurface(capture, window)`。

在系统录屏隐私确认弹窗点击授权（触发 `state:STARTED`）后，立即将应用**退回手机桌面后台并连续滑动桌面持续 20 秒以上**，随后切回应用点击停止。真机落盘的 `p1-screen-spike.json` 原始数据如下：

```json
{
  "running": false,
  "width": 720,
  "height": 1280,
  "encodedFrames": 1525,
  "keyFrames": 26,
  "codecConfigBuffers": 1,
  "totalBytes": 23725105,
  "tsvcSupported": true,
  "firstPtsUs": 0,
  "lastPtsUs": 326471620185945,
  "lastError": 0,
  "events": [
    "start_requested",
    "start_completed",
    "state:STARTED",
    "stop_requested",
    "stop_completed"
  ]
}
```

### 3.3 Windows Media Foundation 跨平台解码与首帧图像检验

将真机录制的 `p1-screen-spike.h264`（`23,725,105` 字节）拉回 Windows 11 宿主机，运行 `HongChuangLink.Probe --inspect-h264 p1-screen-spike.h264 --max-frames 300 --bmp first-frame.bmp`，实测输出如下：

```json
{
  "totalBytes": 23725105,
  "naluCount": 1526,
  "spsCount": 1,
  "ppsCount": 1,
  "idrCount": 26,
  "nonIdrVclCount": 1498,
  "accessUnitCount": 1524,
  "decodedFrameCount": 300,
  "width": 720,
  "height": 1280,
  "hasNonZeroLuma": true
}
```

导出的首帧 `720×1280` 24-bit BGR 图像经人工视觉核验：界面文字、圆角卡片与开关控件边缘锐利清晰，色彩还原准确，经 `IMF2DBuffer.Lock2D` 按真实 `pitch` 行跨度逐行拷贝后无任何内存步长错位或花屏伪影。

### 3.4 预研一提前暴露并解决的关键工程细节

1. **编码器时间戳（`pts`）基准差异**：
   真机数据表明，首个 `AVCODEC_BUFFER_FLAGS_CODEC_DATA`（SPS/PPS）缓冲区的 `attr.pts` 为 `0`，而后续图像帧的 `attr.pts`（如 `326471620185945`）采用的是系统单调时钟基准。因此在阶段 P4 设计媒体帧头相对时间戳（`relativePtsUs`）时，**必须以首帧非 `CODEC_DATA` 视频 VCL 帧的 `pts` 作为零点基准**，不能以 `CODEC_DATA` 帧的 `0` 作为起点。
2. **回调线程死锁防护**：
   `OH_AVScreenCapture` 的 `OnStateChange` 与 `OnError` 回调运行在媒体服务内部回调线程上，若在回调内同步调用 `StopScreenCapture` 或 `Release` 会引发锁重入风险。预研模块采用 `AsyncCleanup()` 分离线程异步回收会话资源，实测启停平滑无阻塞，该模式将直接沿用至阶段 P4 生产代码。
3. **术语准确性约束**：
   采集端 `AVScreenCapture` 到 `OH_VideoEncoder` 之间通过 `OHNativeWindow` Surface 共享图形缓冲区（避免采集侧 CPU 像素拷贝），但编码后的压缩码流仍需经 NAPI 缓冲区通过用户态 TLS Socket 发送，接收端解码后亦需拷贝至 WinUI 3 `WriteableBitmap`；因此在主设计文档中统一表述为**“采集—硬编 Surface 直通（消除采集侧 CPU 像素拷贝）”**，不使用“全链路硬件零拷贝”。

---

## 4. 预研二：`dataTransfer` 长时任务与后台冻结对照实测

### 4.1 对照组：未激活长时任务退后台的系统冻结延迟

在未调用 `startBackgroundRunning`（`hasBackgroundTask: 0`）的状态下将应用按 Home 键切退桌面后台，抓取系统 `AudioBackgroundManager` 内核态/服务态日志：

```text
12-10 18:21:41.047 I C02B87/audio_server/AudioBackgroundManager: [NotifyAppStateChange] pid: 53369 with hasSession: 0, isBack: 1, hasBackgroundTask: 0, isFreeze: 0
12-10 18:21:43.051 I C02B87/audio_server/AudioBackgroundManager: [NotifyFreezeStateChange] pid: 53369 with hasSession: 0, isBack: 1, hasBackgroundTask: 0, isFreeze: 1
```

**实测基线**：在无长时任务保护时，HarmonyOS API 26 真机在应用退至后台仅 **`2.004 秒`** 后即将其置为 `isFreeze: 1` 进程冻结状态，此时一切用户态定时器、Socket 读写与分块上传循环均会被挂起。

### 4.2 实验组：激活 `BackgroundMode.DATA_TRANSFER` + 进度通知刷新

应用在获取用户通知授权后，调用 `backgroundTaskManager.startBackgroundRunning(context, BackgroundMode.DATA_TRANSFER, wantAgent)` 并每秒调用 `notificationManager.publish` 更新进度通知（共 15 次），启动后立即按 Home 键切退桌面后台保持 16 秒。系统服务日志与真机落盘的 `p1-bg-datatransfer.json` 如下：

```text
12-10 18:22:54.757 I C02B87/audio_server/AudioBackgroundManager: [NotifyBackgroundTaskStateChange] pid: 53369 with hasSession: 0, isBack: 0, hasBackgroundTask: 1, isFreeze: 0
12-10 18:22:56.850 I C02B87/audio_server/AudioBackgroundManager: [NotifyAppStateChange] pid: 53369 with hasSession: 0, isBack: 1, hasBackgroundTask: 1, isFreeze: 0
12-10 18:23:10.639 I C02B87/audio_server/AudioBackgroundManager: [NotifyBackgroundTaskStateChange] pid: 53369 with hasSession: 0, isBack: 1, hasBackgroundTask: 0, isFreeze: 0
```

```json
{
  "notificationEnabled": true,
  "ticks": 15,
  "totalDurationMs": 15867,
  "maxTickGapMs": 1100,
  "tickTimestampsMs": [
    1796898174774, 1796898175805, 1796898176841, 1796898177874, 1796898178974,
    1796898180028, 1796898181098, 1796898182180, 1796898183229, 1796898184315,
    1796898185380, 1796898186438, 1796898187485, 1796898188563, 1796898189618
  ]
}
```

**结论**：在 `MRT-AL10`（API 26）真机上，开启 `DATA_TRANSFER` 长时任务并配合持续刷新通知后，应用退至后台全程维持 `hasBackgroundTask: 1, isFreeze: 0`，连续稳定完成全部 `15/15` 次心跳并在后台自行完成报告落盘与长时任务注销，最大心跳间隔仅 `1100 ms`（远优于无长时任务时的 `2.004 s` 即冻结）。

---

## 5. 阶段 P1 综合结论与后续阶段准入判定

| 预研项 | 对应赛题创新点 | 真机判定 | 对后续阶段的架构指导 |
| --- | --- | :---: | --- |
| 预研一：`AVScreenCapture` + Surface + `OH_VideoEncoder` + `audioRecording` 保活 | G4 / M3 | **主方案通过** | P4 直接基于 C++ NAPI 实现 `720p/1080p` 动态码率 + 硬件 TSVC 时域分层推流，首帧 VCL `pts` 归零化，Windows 端采用 Media Foundation `NV12` 解码渲染 |
| 预研二：`DATA_TRANSFER` 长时任务 + 进度通知退后台保活 | G6 | **主方案通过** | P3 实现前台活跃传输流时才按需申请 `DATA_TRANSFER` 长时任务与通知刷新，空闲控制面退后台即优雅休眠并在回前台时通过 `afterSeq` 增量补拉事件；同时保留长时任务异常回收后的分块断点幂等续传兜底 |
| 预研三：跨自定义 CA 信任上下文复用矩阵（E9） | G1 | **复现确认** | P3 全面采用单配对设备单实例 `rcp.Session`（`TrustedDeviceSession`）替代散装 `http.createHttp()`，配对变更/撤销时显式 `close()` 旧会话（详见 [trust-context-reuse.md](../findings/trust-context-reuse.md)） |

---

本文档采用 [CC BY-SA 4.0](../../LICENSE-docs) 许可协议授权。
