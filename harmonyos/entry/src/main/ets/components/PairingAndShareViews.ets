/**
 * @file 扫码与免扫码配对弹窗及系统分享预览视图
 */
import { ScreenShareStatus } from '../model/FrontendModels';
import {
  ScreenResolutionPreset,
  ScreenSessionPhase,
  ScreenSessionUiState,
  ScreenShareSessionManager,
  ScreenStateListener
} from '../media/ScreenShareSession';

function shareStatusLabel(s: ScreenShareStatus): string {
  if (s === 'awaitingConsent') {
    return '等待系统授权';
  }
  if (s === 'connecting') {
    return '连接中';
  }
  if (s === 'streaming') {
    return '共享中';
  }
  if (s === 'stopping') {
    return '正在停止';
  }
  if (s === 'failed') {
    return '共享失败';
  }
  if (s === 'stopped') {
    return '已结束';
  }
  return '未开始';
}

function sessionPhaseLabel(phase: ScreenSessionPhase): string {
  if (phase === 'awaitingConsent') {
    return '等待系统授权';
  }
  if (phase === 'connecting') {
    return '连接中';
  }
  if (phase === 'streaming') {
    return '共享中';
  }
  if (phase === 'stopping') {
    return '正在停止';
  }
  if (phase === 'failed') {
    return '共享失败';
  }
  if (phase === 'stopped') {
    return '已结束';
  }
  return '未开始';
}

function degradationLabel(level: number): string {
  if (level >= 3) {
    return 'L3 重度';
  }
  if (level === 2) {
    return 'L2 中度';
  }
  if (level === 1) {
    return 'L1 轻度';
  }
  return 'L0 正常';
}

function tsvcLabel(active: boolean): string {
  return active ? '已启用' : '未启用';
}

function privacyMaskLabel(masked: boolean): string {
  return masked ? '隐私窗口已遮罩' : '未遮罩';
}

@Component
export struct ScreenShareView {
  @Prop hasPairing: boolean = false;
  @Prop pairedEndpoint: string = '';
  @Prop shareStatus: ScreenShareStatus = 'idle';
  @Prop shareReason: string = '';
  @State private sessionState: ScreenSessionUiState = {
    phase: 'idle',
    statusText: '',
    resolutionText: '',
    fps: 30,
    tsvcActive: false,
    degradationLevel: 0,
    inFlightFrames: 0,
    encodedFrames: 0,
    sentFrames: 0,
    droppedFrames: 0,
    privacyMasked: false,
    ackWindowEnabled: true
  };
  @State private resolutionPreset: ScreenResolutionPreset = '720p';
  @State private ackWindowOn: boolean = true;
  @State private glassTimerPinned: boolean = false;
  @State private glassNowMs: number = 0;
  onRequestShare: () => void = () => {};
  onStopShare: () => void = () => {};
  private sessionManager: ScreenShareSessionManager = ScreenShareSessionManager.shared();
  private stateListener: ScreenStateListener = (state: ScreenSessionUiState) => {};
  private glassTimerId: number = -1;

  aboutToAppear(): void {
    this.applySessionState(this.sessionManager.getState());
    this.resolutionPreset = this.sessionManager.getResolutionPreset();
    this.stateListener = (state: ScreenSessionUiState) => {
      this.applySessionState(state);
    };
    this.sessionManager.addStateListener(this.stateListener);
    this.refreshGlassTimer();
  }

  aboutToDisappear(): void {
    this.sessionManager.removeStateListener(this.stateListener);
    if (this.glassTimerId >= 0) {
      clearInterval(this.glassTimerId);
      this.glassTimerId = -1;
    }
  }

  private applySessionState(state: ScreenSessionUiState): void {
    this.sessionState = state;
    this.ackWindowOn = state.ackWindowEnabled;
    this.refreshGlassTimer();
  }

  /** 玻璃到玻璃秒表：仅手动开启秒表开关测延时时才以 16ms 刷新毫秒读数，日常投屏零额外主线程刷新。 */
  private refreshGlassTimer(): void {
    const shouldRun: boolean = this.glassTimerPinned;
    if (shouldRun && this.glassTimerId < 0) {
      this.glassTimerId = setInterval(() => {
        this.glassNowMs = Date.now() % 100000;
      }, 16);
    } else if (!shouldRun && this.glassTimerId >= 0) {
      clearInterval(this.glassTimerId);
      this.glassTimerId = -1;
    }
  }

  private isSharing(): boolean {
    const phase: ScreenSessionPhase = this.sessionState.phase;
    return phase === 'awaitingConsent' || phase === 'connecting' || phase === 'streaming';
  }

  private presetSwitchable(): boolean {
    const phase: ScreenSessionPhase = this.sessionState.phase;
    return phase === 'idle' || phase === 'stopped' || phase === 'failed';
  }

  private selectPreset(preset: ScreenResolutionPreset): void {
    if (!this.presetSwitchable()) {
      return;
    }
    this.resolutionPreset = preset;
    this.sessionManager.setResolutionPreset(preset);
  }

  private setAckWindow(enabled: boolean): void {
    this.ackWindowOn = enabled;
    this.sessionManager.setAckWindowEnabled(enabled);
  }

  private glassNowText(): string {
    let text: string = (this.glassNowMs % 100000).toString();
    while (text.length < 5) {
      text = '0' + text;
    }
    return text;
  }

  build() {
    Column({ space: 16 }) {
      Column({ space: 10 }) {
        Text('目标电脑')
          .fontSize(12)
          .fontColor('#666666')
        Text(this.hasPairing ? this.pairedEndpoint : '尚未配对电脑')
          .fontSize(16)
          .fontWeight(FontWeight.Medium)
        Text(shareStatusLabel(this.shareStatus))
          .fontSize(13)
          .fontColor('#0A59F7')
        Text('单向无声共享：仅电脑看到手机屏幕，手机不播放声音。')
          .fontSize(13)
          .fontColor('#666666')
        Text('每次发起均由系统弹窗授权屏幕采集；结束共享后自动清屏，不保留画面。')
          .fontSize(13)
          .fontColor('#666666')
        if (this.shareReason.length > 0) {
          Text(this.shareReason)
            .fontSize(13)
            .fontColor('#0A59F7')
        }
      }
      .width('100%')
      .padding(16)
      .borderRadius(12)
      .backgroundColor('#FFFFFF')
      .alignItems(HorizontalAlign.Start)

      Column({ space: 12 }) {
        Text('投屏参数')
          .fontSize(16)
          .fontWeight(FontWeight.Bold)
        Row({ space: 8 }) {
          Button('720p · 30fps（默认低延迟）')
            .id('screen-preset-720p')
            .layoutWeight(1)
            .fontSize(12)
            .height(40)
            .backgroundColor(this.resolutionPreset === '720p' ? '#0A59F7' : '#E6E8EB')
            .fontColor(this.resolutionPreset === '720p' ? '#FFFFFF' : '#182431')
            .enabled(this.presetSwitchable())
            .onClick(() => {
              this.selectPreset('720p');
            })
          Button('1080p · 30fps（高清文字）')
            .id('screen-preset-1080p')
            .layoutWeight(1)
            .fontSize(12)
            .height(40)
            .backgroundColor(this.resolutionPreset === '1080p' ? '#0A59F7' : '#E6E8EB')
            .fontColor(this.resolutionPreset === '1080p' ? '#FFFFFF' : '#182431')
            .enabled(this.presetSwitchable())
            .onClick(() => {
              this.selectPreset('1080p');
            })
        }
        .width('100%')

        Row() {
          Text('接收端 ACK 在途帧控制（防缓冲膨胀）')
            .fontSize(13)
            .fontColor('#465367')
            .layoutWeight(1)
          Toggle({ type: ToggleType.Switch, isOn: this.ackWindowOn })
            .id('screen-ack-window-toggle')
            .onChange((value: boolean) => {
              this.setAckWindow(value);
            })
        }
        .width('100%')
        Text('开关供实验 E8 对照验证，调整于下一次会话生效。')
          .fontSize(12)
          .fontColor('#98A2B3')
        if (!this.presetSwitchable()) {
          Text('共享进行中，分辨率档位将于下一次会话生效。')
            .fontSize(12)
            .fontColor('#98A2B3')
        }
      }
      .width('100%')
      .padding(16)
      .borderRadius(12)
      .backgroundColor('#FFFFFF')
      .alignItems(HorizontalAlign.Start)

      Column({ space: 8 }) {
        Text('实时投屏指标')
          .fontSize(16)
          .fontWeight(FontWeight.Bold)
        Text('当前状态：' + sessionPhaseLabel(this.sessionState.phase) +
          (this.sessionState.statusText.length > 0 ? '（' + this.sessionState.statusText + '）' : ''))
          .fontSize(13)
          .fontColor('#465367')
        Text('分辨率：' + this.sessionState.resolutionText + ' · ' + this.sessionState.fps + ' fps')
          .fontSize(13)
          .fontColor('#465367')
        Text('硬件 TSVC 状态：' + tsvcLabel(this.sessionState.tsvcActive))
          .fontSize(13)
          .fontColor('#465367')
        Text('当前降级等级：' + degradationLabel(this.sessionState.degradationLevel))
          .fontSize(13)
          .fontColor(this.sessionState.degradationLevel > 0 ? '#B45309' : '#465367')
        Text('在途未确认帧数：' + this.sessionState.inFlightFrames)
          .fontSize(13)
          .fontColor('#465367')
        Text('已发帧数 / 丢帧数：' + this.sessionState.sentFrames + ' / ' + this.sessionState.droppedFrames)
          .fontSize(13)
          .fontColor('#465367')
        Text('隐私窗口遮罩：' + privacyMaskLabel(this.sessionState.privacyMasked))
          .fontSize(13)
          .fontColor('#465367')
      }
      .width('100%')
      .padding(16)
      .borderRadius(12)
      .backgroundColor('#FFFFFF')
      .alignItems(HorizontalAlign.Start)

      Column({ space: 8 }) {
        Row() {
          Text('毫秒级电子秒表（供 240fps 慢动作玻璃到玻璃测延）')
            .fontSize(13)
            .fontColor('#465367')
            .layoutWeight(1)
          Toggle({ type: ToggleType.Switch, isOn: this.glassTimerPinned })
            .id('screen-glass-timer-toggle')
            .onChange((value: boolean) => {
              this.glassTimerPinned = value;
              this.refreshGlassTimer();
            })
        }
        .width('100%')
        if (this.glassTimerPinned) {
          Text(this.glassNowText())
            .fontSize(44)
            .fontWeight(FontWeight.Bold)
            .fontFamily('monospace')
            .fontColor('#0A59F7')
            .width('100%')
            .textAlign(TextAlign.Center)
        }
        Text('无需切去第三方秒表应用：另一台手机 240fps 慢动作同框拍下手机屏与电脑屏，即可完成实验 E6 玻璃到玻璃延迟标定。')
          .fontSize(12)
          .fontColor('#98A2B3')
      }
      .id('screen-glass-timer')
      .width('100%')
      .padding(16)
      .borderRadius(12)
      .backgroundColor('#FFFFFF')
      .alignItems(HorizontalAlign.Start)

      if (this.isSharing()) {
        Button('停止共享')
          .id('stop-screen-share')
          .width('100%')
          .height(44)
          .backgroundColor('#D93026')
          .onClick(() => this.onStopShare())
      } else {
        Button('发起屏幕共享')
          .id('request-screen-share')
          .width('100%')
          .height(44)
          .backgroundColor('#0A59F7')
          .onClick(() => this.onRequestShare())
      }
    }
    .width('100%')
    .padding(16)
    .alignItems(HorizontalAlign.Start)
  }
}
