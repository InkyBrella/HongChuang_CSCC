/**
 * @file 文本/文件发送交互视图与默认折叠开发者诊断区的设置页
 */
import { common } from '@kit.AbilityKit';
import { AutoConnectOption, createAutoConnectOptions, SendDraft } from '../model/FrontendModels';
import { InboundComputerMessage } from '../messages/MessageClient';
import {
  AutoConnectMode,
  loadDiscoveryPreferences,
  loadForegroundAutoCopySetting,
  loadForegroundAutoSendClipboardSetting,
  saveDiscoveryPreferences,
  saveForegroundAutoCopySetting,
  saveForegroundAutoSendClipboardSetting
} from '../services/DiscoveryUiBridge';

function formatInboundTime(ms: number): string {
  const date = new Date(ms);
  const month = date.getMonth() + 1;
  const day = date.getDate();
  const hours = date.getHours();
  const minutes = date.getMinutes();
  const monthText = month < 10 ? '0' + String(month) : String(month);
  const dayText = day < 10 ? '0' + String(day) : String(day);
  const hourText = hours < 10 ? '0' + String(hours) : String(hours);
  const minuteText = minutes < 10 ? '0' + String(minutes) : String(minutes);
  return monthText + '-' + dayText + ' ' + hourText + ':' + minuteText;
}

@Component
export struct SendConfirmView {
  @Link draft: SendDraft;
  @Prop hasPairing: boolean = false;
  @Prop pairedEndpoint: string = '';
  @Prop pairedDeviceId: string = '';
  @Prop pendingQueueCount: number = 0;
  @Prop inboundMessages: InboundComputerMessage[] = [];
  @Prop clockSyncSummary: string = '';
  onPasteSuccess: () => void = () => {};
  onPasteDeny: () => void = () => {};
  onSendDraft: () => void = () => {};
  onClearDraft: () => void = () => {};
  onRetryQueue: () => void = () => {};
  onClearQueue: () => void = () => {};
  onCopyInbound: (content: string) => void = () => {};
  onClearInbound: () => void = () => {};

  private draftStatusColor(): string {
    if (this.draft.sendStatus === 'failed') {
      return '#D93026';
    }
    if (this.draft.sendStatus === 'sent') {
      return '#15803D';
    }
    if (this.draft.sendStatus === 'queued') {
      return '#D97706';
    }
    return '#0A59F7';
  }

  build() {
    Column({ space: 12 }) {
      Text(this.hasPairing ? '目标电脑：' + this.pairedEndpoint : '尚未配对电脑，请先完成扫码配对')
        .fontSize(14)
        .fontColor(this.hasPairing ? '#333333' : '#D93026')
        .width('100%')
      PasteButton({ icon: PasteIconStyle.LINES, text: PasteDescription.PASTE, buttonType: ButtonType.Capsule })
        .id('send-confirm-paste')
        .padding({ left: 16, right: 16, top: 10, bottom: 10 })
        .onClick((_event: ClickEvent, result: PasteButtonOnClickResult) => {
          if (result === PasteButtonOnClickResult.SUCCESS) {
            this.onPasteSuccess();
          } else {
            this.onPasteDeny();
          }
        })
      Column({ space: 6 }) {
        Text('来源：' + (this.draft.sourceLabel.length > 0 ? this.draft.sourceLabel : '未选择')).fontSize(12).fontColor('#666666').width('100%')
        Text('标题：' + (this.draft.title.length > 0 ? this.draft.title : '暂无草稿')).fontSize(13).fontColor('#333333').width('100%')
        if (this.draft.sizeText.length > 0) {
          Text('大小：' + this.draft.sizeText).fontSize(12).fontColor('#666666').width('100%')
        }
        TextArea({ text: this.draft.content, placeholder: '在此输入或编辑要发送的文本内容' })
          .id('send-confirm-input')
          .fontSize(13)
          .height(90)
          .width('100%')
          .onChange((value: string) => {
            this.draft.content = value;
            this.draft.sendStatus = value.trim().length > 0 ? 'ready' : 'empty';
          })
        if (this.draft.statusMessage.length > 0) {
          Text(this.draft.statusMessage)
            .fontSize(12)
            .fontColor(this.draftStatusColor())
            .width('100%')
        }
      }
      .width('100%')
      .padding(10)
      .borderRadius(8)
      .backgroundColor('#F7F8FA')
      Row({ space: 8 }) {
        Button('清空草稿').fontSize(13).layoutWeight(1).backgroundColor('#E8EAED').fontColor('#333333').onClick(() => { this.onClearDraft(); })
        Button(this.draft.sendStatus === 'sending' ? '发送中…' : '确认发送')
          .id('send-confirm-submit')
          .fontSize(13)
          .layoutWeight(1)
          .enabled(this.draft.sendStatus !== 'sending')
          .onClick(() => { this.onSendDraft(); })
      }
      .width('100%')
      if (this.pendingQueueCount > 0) {
        Row({ space: 8 }) {
          Text('离线待发队列：' + String(this.pendingQueueCount) + ' 条消息等待送达（连接恢复后自动幂等重发）')
            .fontSize(12)
            .fontColor('#D97706')
            .layoutWeight(1)
          Button('立即重发')
            .id('send-queue-flush')
            .fontSize(11)
            .height(28)
            .backgroundColor('#FDEBD2')
            .fontColor('#D97706')
            .onClick(() => { this.onRetryQueue(); })
          Button('清空队列')
            .id('send-queue-clear')
            .fontSize(11)
            .height(28)
            .backgroundColor('#FDE8E4')
            .fontColor('#D93026')
            .onClick(() => { this.onClearQueue(); })
        }
        .width('100%')
        .padding(10)
        .borderRadius(8)
        .backgroundColor('#FEF6E7')
      }
      Column({ space: 8 }) {
        Row() {
          Text('电脑发来的文本与链接')
            .fontSize(14)
            .fontColor('#333333')
            .layoutWeight(1)
          if (this.inboundMessages.length > 0) {
            Button('清空记录')
              .id('inbound-msg-clear')
              .fontSize(11)
              .height(26)
              .backgroundColor('#E8EAED')
              .fontColor('#333333')
              .onClick(() => { this.onClearInbound(); })
          }
        }
        .width('100%')
        if (this.inboundMessages.length === 0) {
          Text('暂无电脑发来的消息。电脑端在收件箱发送的文本与链接（含后台期间离线消息）会自动补拉并显示在此处。')
            .fontSize(12)
            .fontColor('#666666')
            .width('100%')
        } else {
          ForEach(this.inboundMessages, (item: InboundComputerMessage) => {
            Column({ space: 6 }) {
              Row({ space: 6 }) {
                Text(item.kind === 'link' ? '链接' : '文本')
                  .fontSize(10)
                  .fontColor(item.kind === 'link' ? '#0A59F7' : '#5B6B82')
                  .backgroundColor(item.kind === 'link' ? '#E8F1FF' : '#EEF2F7')
                  .padding({ left: 6, right: 6, top: 2, bottom: 2 })
                  .borderRadius(4)
                Text(item.deviceName + ' · ' + formatInboundTime(item.createdAtMs))
                  .fontSize(11)
                  .fontColor('#666666')
                  .layoutWeight(1)
                Button('复制')
                  .id('inbound-copy-' + item.messageId)
                  .fontSize(11)
                  .height(24)
                  .backgroundColor('#E8EAED')
                  .fontColor('#333333')
                  .onClick(() => { this.onCopyInbound(item.content); })
              }
              .width('100%')
              Text(item.content)
                .fontSize(13)
                .fontColor('#333333')
                .width('100%')
                .copyOption(CopyOptions.LocalDevice)
            }
            .width('100%')
            .padding(8)
            .borderRadius(8)
            .backgroundColor('#FFFFFF')
            .alignItems(HorizontalAlign.Start)
          }, (item: InboundComputerMessage) => item.messageId)
        }
      }
      .width('100%')
      .padding(12)
      .borderRadius(8)
      .backgroundColor('#F7F8FA')
      .alignItems(HorizontalAlign.Start)
    }
    .width('100%')
    .padding(12)
  }
}

@Component
export struct SettingsPrivacyView {
  @Prop hasPairing: boolean = false;
  @Prop pairedEndpoint: string = '';
  @Prop pairedDeviceId: string = '';
  onOpenPair: () => void = () => {};
  onOpenDiagnostics: () => void = () => {};

  @State private autoScanEnabled: boolean = true;
  @State private autoConnectMode: string = 'defaultOnly';
  @State private autoConnectOptions: AutoConnectOption[] = [];
  @State private discoveryStatus: string = '';
  @State private discoveryFailed: boolean = false;
  @State private savingPreferences: boolean = false;
  @State private devSectionExpanded: boolean = false;
  @State private autoCopyForegroundText: boolean = false;
  @State private autoSendForegroundClipboard: boolean = false;
  @State private autoCopyStatus: string = '';
  @State private autoCopyFailed: boolean = false;
  @State private isDebug: boolean = false;
  private discoveryStatusTimer: number = -1;
  private autoCopyStatusTimer: number = -1;

  aboutToAppear(): void {
    try {
      const context = this.hostContext();
      this.isDebug = context !== undefined && context.applicationInfo.debug === true;
    } catch (_) {
      this.isDebug = false;
    }
    this.autoConnectOptions = createAutoConnectOptions();
    this.loadDiscovery();
  }

  aboutToDisappear(): void {
    this.clearDiscoveryStatusTimer();
    this.clearAutoCopyStatusTimer();
  }

  private clearDiscoveryStatusTimer(): void {
    if (this.discoveryStatusTimer >= 0) {
      clearTimeout(this.discoveryStatusTimer);
      this.discoveryStatusTimer = -1;
    }
  }

  private clearAutoCopyStatusTimer(): void {
    if (this.autoCopyStatusTimer >= 0) {
      clearTimeout(this.autoCopyStatusTimer);
      this.autoCopyStatusTimer = -1;
    }
  }

  private hostContext(): common.Context | undefined {
    return this.getUIContext().getHostContext();
  }

  private async loadDiscovery(): Promise<void> {
    const context = this.hostContext();
    if (context === undefined) {
      return;
    }
    const prefs = await loadDiscoveryPreferences(context);
    this.autoScanEnabled = prefs.autoScanEnabled;
    this.autoConnectMode = prefs.autoConnectMode;
    this.autoCopyForegroundText = await loadForegroundAutoCopySetting(context);
    this.autoSendForegroundClipboard = await loadForegroundAutoSendClipboardSetting(context);
  }

  private async persistAutoCopy(enabled: boolean): Promise<void> {
    const context = this.hostContext();
    if (context === undefined) {
      return;
    }
    try {
      await saveForegroundAutoCopySetting(context, enabled);
      this.autoCopyStatus = enabled ? '已开启前台收到电脑文本自动复制到剪贴板。' : '已关闭前台收到电脑文本自动复制到剪贴板。';
      this.autoCopyFailed = false;
    } catch (_) {
      this.autoCopyStatus = '保存剪贴板设置失败，请稍后重试。';
      this.autoCopyFailed = true;
    }
    this.clearAutoCopyStatusTimer();
    this.autoCopyStatusTimer = setTimeout(() => {
      this.autoCopyStatus = '';
      this.autoCopyStatusTimer = -1;
    }, 3500);
  }

  private async persistAutoSendClipboard(enabled: boolean): Promise<void> {
    const context = this.hostContext();
    if (context === undefined) {
      return;
    }
    try {
      await saveForegroundAutoSendClipboardSetting(context, enabled);
      this.autoCopyStatus = enabled ? '已开启剪贴板更新后进入前台自动发往在线电脑。' : '已关闭剪贴板更新后进入前台自动发送。';
      this.autoCopyFailed = false;
    } catch (_) {
      this.autoCopyStatus = '保存剪贴板设置失败，请稍后重试。';
      this.autoCopyFailed = true;
    }
    this.clearAutoCopyStatusTimer();
    this.autoCopyStatusTimer = setTimeout(() => {
      this.autoCopyStatus = '';
      this.autoCopyStatusTimer = -1;
    }, 3500);
  }

  private async persist(autoScanEnabled: boolean, mode: string): Promise<void> {
    const context = this.hostContext();
    if (context === undefined || this.savingPreferences) {
      return;
    }
    this.savingPreferences = true;
    const normalized: AutoConnectMode = mode === 'never' || mode === 'allPaired' ? mode : 'defaultOnly';
    try {
      await saveDiscoveryPreferences(context, { autoScanEnabled: autoScanEnabled, autoConnectMode: normalized });
      this.discoveryStatus = '已保存设备发现与自动连接设置。';
      this.discoveryFailed = false;
      this.scheduleDiscoveryStatusClear();
    } catch (_) {
      this.discoveryStatus = '保存设置失败，请稍后重试。';
      this.discoveryFailed = true;
      this.scheduleDiscoveryStatusClear();
    } finally {
      this.savingPreferences = false;
    }
  }

  private scheduleDiscoveryStatusClear(): void {
    if (this.discoveryStatus.length === 0) {
      return;
    }
    this.clearDiscoveryStatusTimer();
    this.discoveryStatusTimer = setTimeout(() => {
      this.discoveryStatus = '';
      this.discoveryStatusTimer = -1;
    }, 3500);
  }

  @Builder
  ModeSegment(option: AutoConnectOption) {
    Text(option.label)
      .id(`auto-connect-${option.mode}`)
      .fontSize(12)
      .fontColor(this.autoConnectMode === option.mode ? '#FFFFFF' : '#182431')
      .backgroundColor(this.autoConnectMode === option.mode ? '#0A59F7' : '#F0F2F5')
      .padding({ left: 10, right: 10, top: 8, bottom: 8 })
      .borderRadius(8)
      .layoutWeight(1)
      .textAlign(TextAlign.Center)
      .onClick(() => {
        if (this.autoConnectMode === option.mode) {
          return;
        }
        this.autoConnectMode = option.mode;
        this.persist(this.autoScanEnabled, option.mode);
      })
  }

  build() {
    Column({ space: 12 }) {
      Text('已配对设备').fontSize(14).fontColor('#666666').width('100%')
      if (!this.hasPairing) {
        Text('暂无已保存的配对电脑。').fontSize(13).fontColor('#666666').width('100%')
        Button('去扫码配对')
          .fontSize(13)
          .height(34)
          .width('100%')
          .onClick(() => { this.onOpenPair(); })
      } else {
        Column({ space: 6 }) {
          Text('Windows 电脑').fontSize(14).fontColor('#333333').width('100%')
          Text(this.pairedEndpoint).fontSize(11).fontColor('#666666').width('100%')
          Text('设备 ID：' + this.pairedDeviceId).fontSize(11).fontColor('#666666').width('100%')
          Button('重新扫码更换')
            .fontSize(12)
            .height(30)
            .backgroundColor('#FDE8E4')
            .fontColor('#D93026')
            .onClick(() => { this.onOpenPair(); })
        }
        .width('100%')
        .alignItems(HorizontalAlign.Start)
        .padding({ top: 6, bottom: 6 })
      }

      Column({ space: 10 }) {
        Text('设备发现与自动连接').fontSize(14).fontColor('#666666').width('100%')
        Row() {
          Column({ space: 2 }) {
            Text('进入应用自动扫描局域网电脑').fontSize(14).fontColor('#333333').width('100%')
            Text('关闭后仍可手动点击「扫描附近电脑」。').fontSize(11).fontColor('#666666').width('100%')
          }
          .alignItems(HorizontalAlign.Start)
          .layoutWeight(1)
          Toggle({ type: ToggleType.Switch, isOn: this.autoScanEnabled })
            .id('auto-scan-toggle')
            .onChange((isOn: boolean) => {
              this.autoScanEnabled = isOn;
              this.persist(isOn, this.autoConnectMode);
            })
        }
        .width('100%')

        Text('自动连接方式').fontSize(13).fontColor('#333333').width('100%')
        Row({ space: 8 }) {
          ForEach(this.autoConnectOptions, (option: AutoConnectOption) => {
            this.ModeSegment(option)
          }, (option: AutoConnectOption) => option.mode + '|' + (this.autoConnectMode === option.mode ? '1' : '0'))
        }
        .width('100%')

        Text(this.discoveryStatus.length > 0
          ? this.discoveryStatus
          : '仅默认连接设备：仅当默认连接设备在线时自动连接。')
          .id('discovery-settings-status')
          .fontSize(11)
          .fontColor(this.discoveryFailed ? '#D93026' : '#666666')
          .width('100%')
      }
      .width('100%')
      .padding(12)
      .borderRadius(8)
      .backgroundColor('#F7F8FA')
      .alignItems(HorizontalAlign.Start)

      Column({ space: 10 }) {
        Text('消息与剪贴板').fontSize(14).fontColor('#666666').width('100%')
        Row() {
          Column({ space: 2 }) {
            Text('前台收到电脑文本自动复制到剪贴板').fontSize(14).fontColor('#333333').width('100%')
            Text('开启后，应用处于前台时收到电脑发来的文本或链接将自动写入本机剪贴板（不跨设备同步）。')
              .fontSize(11)
              .fontColor('#666666')
              .width('100%')
          }
          .alignItems(HorizontalAlign.Start)
          .layoutWeight(1)
          Toggle({ type: ToggleType.Switch, isOn: this.autoCopyForegroundText })
            .id('auto-copy-foreground-toggle')
            .onChange((isOn: boolean) => {
              if (this.autoCopyForegroundText === isOn) {
                return;
              }
              this.autoCopyForegroundText = isOn;
              this.persistAutoCopy(isOn);
            })
        }
        .width('100%')
        Row() {
          Column({ space: 2 }) {
            Text('剪贴板更新后进入前台自动发送至电脑').fontSize(14).fontColor('#333333').width('100%')
            Text('在外部复制新文本再进入本应用前台时，若电脑在线或自动连接成功，将在底部弹出 5 秒确认弹窗（仅在点击后读取剪贴板，疑似验证码/密码将跳过发送）。')
              .fontSize(11)
              .fontColor('#666666')
              .width('100%')
          }
          .alignItems(HorizontalAlign.Start)
          .layoutWeight(1)
          Toggle({ type: ToggleType.Switch, isOn: this.autoSendForegroundClipboard })
            .id('auto-send-foreground-clipboard-toggle')
            .onChange((isOn: boolean) => {
              if (this.autoSendForegroundClipboard === isOn) {
                return;
              }
              this.autoSendForegroundClipboard = isOn;
              this.persistAutoSendClipboard(isOn);
            })
        }
        .width('100%')
        if (this.autoCopyStatus.length > 0) {
          Text(this.autoCopyStatus)
            .id('auto-copy-settings-status')
            .fontSize(11)
            .fontColor(this.autoCopyFailed ? '#D93026' : '#666666')
            .width('100%')
        }
      }
      .width('100%')
      .padding(12)
      .borderRadius(8)
      .backgroundColor('#F7F8FA')
      .alignItems(HorizontalAlign.Start)

      Text('隐私说明').fontSize(14).fontColor('#666666').width('100%')
      Text('本应用仅在局域网内传输数据；剪贴板双向自动同步默认均关闭，仅在你主动开启对应开关且应用处于前台时生效；不收集、不上传任何内容。')
        .fontSize(12)
        .fontColor('#666666')
        .width('100%')
      if (this.isDebug) {
        Column({ space: 8 }) {
          Row() {
            Text('开发者与实验诊断')
              .fontSize(13)
              .fontColor('#333333')
              .layoutWeight(1)
            Text(this.devSectionExpanded ? '收起 ▲' : '展开 ▼')
              .fontSize(12)
              .fontColor('#666666')
          }
          .width('100%')
          .onClick(() => { this.devSectionExpanded = !this.devSectionExpanded; })

          if (this.devSectionExpanded) {
            Text('用于网络连通性自检、信任上下文验证与吞吐量基准实验（仅 Debug 构建可见）。')
              .fontSize(12)
              .fontColor('#666666')
              .width('100%')
            Button('进入开发者与实验诊断')
              .id('settings-open-diagnostics')
              .fontSize(13)
              .width('100%')
              .backgroundColor('#E8EAED')
              .fontColor('#333333')
              .onClick(() => { this.onOpenDiagnostics(); })
          }
        }
        .width('100%')
        .padding(12)
        .borderRadius(8)
        .backgroundColor('#F7F8FA')
        .alignItems(HorizontalAlign.Start)
      }
    }
    .width('100%')
    .padding(12)
  }
}
