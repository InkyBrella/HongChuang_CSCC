/**
 * @file 应用主页面：状态编排、配对流程、控制通道事件与双端文件/消息协同入口。
 */
import { pasteboard } from '@kit.BasicServicesKit';
import { common } from '@kit.AbilityKit';
import { ScreenShareStatus, SendDraft } from '../model/FrontendModels';
import { ScreenShareView } from '../components/PairingAndShareViews';
import { SendConfirmView, SettingsPrivacyView } from '../components/SendAndSettingsViews';
import { DeviceDetailView, DevicesTabView, ReceiveShareView, TransfersTabView } from '../components/TabsAndDetailViews';
import { DiagnosticsView } from '../diagnostics/DiagnosticsView';
import {
  loadPairingSummary,
  loadStoredPairing,
  loadStoredPairingByDevice,
  SavedPairingSummary
} from '../pairing/PairingAsset';
import {
  classifyTextOrLink,
  clearInboundComputerMessages,
  clearPendingMessages,
  flushPendingMessages,
  InboundComputerMessage,
  loadInboundComputerMessages,
  loadPendingMessages,
  sendOrQueueMessage,
  subscribeMessageQueueChanged,
  unsubscribeMessageQueueChanged,
  utf8ByteLength
} from '../messages/MessageClient';
import {
  consumePendingIncomingShare,
  IncomingSharePayload,
  subscribeAbilityForeground,
  subscribeIncomingShare,
  subscribeWindowFocusActive,
  unsubscribeAbilityForeground,
  unsubscribeIncomingShare,
  unsubscribeWindowFocusActive
} from '../services/SystemShareBridge';
import {
  clearForegroundClipboardTimers,
  ClipboardToastCallback,
  confirmForegroundClipboardQuickSend,
  ConnectionNoticeKind,
  dismissForegroundClipboardPrompt,
  ForegroundClipboardPrompt,
  getComputerClockSync,
  markAppPasteboardWrite,
  resumeControlOnForeground,
  scheduleForegroundClipboardCheck,
  stopDiscoveryResponder,
  subscribeClipboardToast,
  subscribeConnectionNotices,
  subscribeControlEvents,
  subscribeForegroundClipboardPrompt,
  syncDiscoveryResponder,
  suspendControlForBackground,
  unsubscribeClipboardToast,
  unsubscribeConnectionNotices,
  unsubscribeControlEvents,
  unsubscribeForegroundClipboardPrompt
} from '../services/DiscoveryUiBridge';
import { prepareUpload } from '../upload/UploadFile';
import { loadUploadDraft, saveUploadDraft } from '../upload/UploadDraftStore';
import { cancelUpload, hasActiveUpload } from '../upload/UploadClient';
import {
  ScreenSessionUiState,
  ScreenShareSessionManager,
  ScreenStateListener
} from '../media/ScreenShareSession';

@Entry
@Component
struct Index {
  @State private navStack: NavPathStack = new NavPathStack();
  @State private currentTab: number = 0;
  @State private draft: SendDraft = {
    kind: 'empty',
    title: '',
    content: '',
    sizeText: '',
    sourceLabel: '',
    sendStatus: 'empty',
    statusMessage: ''
  };
  @State private shareStatus: ScreenShareStatus = 'idle';
  @State private shareReason: string = '';
  @State private savedPairing: SavedPairingSummary | undefined = undefined;
  @State private loadingPairing: boolean = false;
  @State private noticeVisible: boolean = false;
  @State private noticeMessage: string = '';
  @State private noticeKind: ConnectionNoticeKind = 'online_manual';
  @State private pendingMessageCount: number = 0;
  @State private inboundMessages: InboundComputerMessage[] = [];
  @State private clockSyncText: string = '';
  private noticeHideTimer: number = -1;
  private handlingShareFile: boolean = false;

  private controlEventHandler: () => void = () => {};
  private connectionNoticeHandler: (kind: ConnectionNoticeKind, message: string) => void =
    (kind: ConnectionNoticeKind, message: string) => {};
  private messageQueueHandler: () => void = () => {};
  private incomingShareHandler: (payload: IncomingSharePayload) => void =
    (payload: IncomingSharePayload) => {};
  private abilityForegroundHandler: () => void = () => {};
  private screenStateListener: ScreenStateListener = (state: ScreenSessionUiState) => {};
  @State private clipboardPrompt: ForegroundClipboardPrompt = {
    visible: false,
    targetDeviceId: '',
    targetDeviceName: '',
    changeCount: 0
  };
  private clipboardPromptHandler: (prompt: ForegroundClipboardPrompt) => void =
    (prompt: ForegroundClipboardPrompt) => {};
  @State private clipboardCountdownSec: number = 5;
  @State private isDebug: boolean = false;
  private clipboardCountdownTimer: number = -1;
  private clipboardToastHandler: ClipboardToastCallback = (_msg: string) => {};
  private windowFocusHandler: () => void = () => {};

  aboutToAppear(): void {
    try {
      const initCtx = this.hostContext();
      this.isDebug = initCtx !== undefined && initCtx.applicationInfo.debug === true;
    } catch (_) {
      this.isDebug = false;
    }
    this.controlEventHandler = () => {
      this.refreshSavedPairing();
      this.refreshMessageState();
    };
    this.connectionNoticeHandler = (kind: ConnectionNoticeKind, message: string) => {
      this.showConnectionNotice(kind, message);
    };
    this.messageQueueHandler = () => {
      this.refreshMessageState();
    };
    this.incomingShareHandler = (payload: IncomingSharePayload) => {
      this.handleIncomingShare(payload);
    };
    this.abilityForegroundHandler = () => {
      this.refreshSavedPairing();
      this.triggerAutoConnect();
      this.refreshMessageState();
      const pendingShare = consumePendingIncomingShare();
      if (pendingShare !== undefined) {
        this.handleIncomingShare(pendingShare);
      }
      const fgCtx = this.hostContext();
      if (fgCtx !== undefined) {
        scheduleForegroundClipboardCheck(fgCtx);
      }
    };
    this.clipboardPromptHandler = (prompt: ForegroundClipboardPrompt) => {
      this.clipboardPrompt = prompt;
      if (prompt.visible) {
        this.startClipboardCountdown();
      } else {
        this.clearClipboardCountdownTimer();
      }
    };
    this.clipboardToastHandler = (message: string) => {
      this.getUIContext().getPromptAction().showToast({ message: message, duration: 2500 });
    };
    this.windowFocusHandler = () => {
      const focusCtx = this.hostContext();
      if (focusCtx !== undefined) {
        scheduleForegroundClipboardCheck(focusCtx);
      }
    };
    this.refreshSavedPairing();
    this.screenStateListener = (state: ScreenSessionUiState) => {
      this.shareStatus = state.phase;
      this.shareReason = state.statusText;
    };
    const initialScreenState: ScreenSessionUiState = ScreenShareSessionManager.shared().getState();
    this.shareStatus = initialScreenState.phase;
    this.shareReason = initialScreenState.statusText;
    ScreenShareSessionManager.shared().addStateListener(this.screenStateListener);
    subscribeControlEvents(this.controlEventHandler);
    subscribeConnectionNotices(this.connectionNoticeHandler);
    subscribeMessageQueueChanged(this.messageQueueHandler);
    subscribeIncomingShare(this.incomingShareHandler);
    subscribeAbilityForeground(this.abilityForegroundHandler);
    subscribeForegroundClipboardPrompt(this.clipboardPromptHandler);
    subscribeClipboardToast(this.clipboardToastHandler);
    subscribeWindowFocusActive(this.windowFocusHandler);
    this.triggerAutoConnect();
    this.refreshMessageState();
    const initialShare = consumePendingIncomingShare();
    if (initialShare !== undefined) {
      this.handleIncomingShare(initialShare);
    }
  }

  onPageShow(): void {
    this.refreshSavedPairing();
    this.triggerAutoConnect();
  }

  onPageHide(): void {
    stopDiscoveryResponder();
    suspendControlForBackground();
    this.clearClipboardCountdownTimer();
  }

  aboutToDisappear(): void {
    clearForegroundClipboardTimers();
    unsubscribeControlEvents(this.controlEventHandler);
    ScreenShareSessionManager.shared().removeStateListener(this.screenStateListener);
    unsubscribeConnectionNotices(this.connectionNoticeHandler);
    unsubscribeMessageQueueChanged(this.messageQueueHandler);
    unsubscribeIncomingShare(this.incomingShareHandler);
    unsubscribeAbilityForeground(this.abilityForegroundHandler);
    unsubscribeForegroundClipboardPrompt(this.clipboardPromptHandler);
    unsubscribeClipboardToast(this.clipboardToastHandler);
    this.clearClipboardCountdownTimer();
    unsubscribeWindowFocusActive(this.windowFocusHandler);
    stopDiscoveryResponder();
    if (this.noticeHideTimer >= 0) {
      clearTimeout(this.noticeHideTimer);
      this.noticeHideTimer = -1;
    }
  }

  private clearClipboardCountdownTimer(): void {
    if (this.clipboardCountdownTimer >= 0) {
      clearInterval(this.clipboardCountdownTimer);
      this.clipboardCountdownTimer = -1;
    }
  }

  private cancelClipboardModal(): void {
    const count: number = this.clipboardPrompt.changeCount;
    this.clearClipboardCountdownTimer();
    this.clipboardPrompt = { visible: false, targetDeviceId: '', targetDeviceName: '', changeCount: 0 };
    const ctx = this.hostContext();
    if (ctx !== undefined) {
      dismissForegroundClipboardPrompt(ctx, count).catch(() => {});
    }
  }

  private startClipboardCountdown(): void {
    this.clearClipboardCountdownTimer();
    this.clipboardCountdownSec = 5;
    this.clipboardCountdownTimer = setInterval(() => {
      if (!this.clipboardPrompt.visible) {
        this.clearClipboardCountdownTimer();
        return;
      }
      if (this.clipboardCountdownSec <= 1) {
        this.cancelClipboardModal();
        return;
      }
      this.clipboardCountdownSec -= 1;
    }, 1000);
  }

  private showConnectionNotice(kind: ConnectionNoticeKind, message: string): void {
    this.noticeKind = kind;
    this.noticeMessage = message;
    this.noticeVisible = true;
    this.getUIContext().getPromptAction().showToast({ message: message, duration: 2800 });
    this.refreshSavedPairing();
    if (this.noticeHideTimer >= 0) {
      clearTimeout(this.noticeHideTimer);
      this.noticeHideTimer = -1;
    }
    this.noticeHideTimer = setTimeout(() => {
      this.noticeVisible = false;
      this.noticeHideTimer = -1;
    }, 5000);
  }

  private dismissConnectionNotice(): void {
    this.noticeVisible = false;
    if (this.noticeHideTimer >= 0) {
      clearTimeout(this.noticeHideTimer);
      this.noticeHideTimer = -1;
    }
  }

  private noticeColor(): string {
    if (this.noticeKind === 'revoked') {
      return '#D93026';
    }
    if (this.noticeKind === 'offline') {
      return '#5B6B82';
    }
    return '#15803D';
  }

  private noticeBackground(): string {
    if (this.noticeKind === 'revoked') {
      return '#FDE8E4';
    }
    if (this.noticeKind === 'offline') {
      return '#EEF2F7';
    }
    return '#E8F8EC';
  }

  private hostContext(): common.Context | undefined {
    return this.getUIContext().getHostContext();
  }

  private triggerAutoConnect(): void {
    const context = this.hostContext();
    if (context === undefined) {
      return;
    }
    resumeControlOnForeground(context).catch(() => {
    });
    syncDiscoveryResponder(context).catch(() => {
    });
  }

  private async refreshSavedPairing(): Promise<void> {
    if (this.loadingPairing) {
      return;
    }
    this.loadingPairing = true;
    try {
      this.savedPairing = await loadPairingSummary();
    } catch (_) {
      this.savedPairing = undefined;
    } finally {
      this.loadingPairing = false;
    }
  }

  private async refreshMessageState(): Promise<void> {
    const context = this.hostContext();
    if (context === undefined) {
      return;
    }
    try {
      const pending = await loadPendingMessages(context);
      this.pendingMessageCount = pending.length;
      this.inboundMessages = await loadInboundComputerMessages(context);
    } catch (_) {
    }
    this.refreshClockSyncText();
  }

  private refreshClockSyncText(): void {
    if (this.savedPairing === undefined) {
      this.clockSyncText = '';
      return;
    }
    const snap = getComputerClockSync(this.savedPairing.deviceId);
    if (snap === undefined || snap === null || snap.sampleCount <= 0) {
      this.clockSyncText = '';
      return;
    }
    this.clockSyncText = '时钟同步：偏移 ' + (snap.offsetUs / 1000).toFixed(2) +
      ' ms · 最小 RTT ' + (snap.minRttUs / 1000).toFixed(2) +
      ' ms（' + String(snap.sampleCount) + ' 样本）';
  }

  private async retryPendingQueue(): Promise<void> {
    const context = this.hostContext();
    if (context === undefined || this.savedPairing === undefined) {
      return;
    }
    try {
      await flushPendingMessages(context, this.savedPairing.deviceId);
    } catch (_) {
    }
    this.refreshMessageState();
  }

  private async clearPendingQueue(): Promise<void> {
    const context = this.hostContext();
    if (context === undefined) {
      return;
    }
    const res = await this.getUIContext().getPromptAction().showDialog({
      title: '确认清空待发队列',
      message: '清空后所有待发送消息将被删除，且无法恢复。',
      buttons: [
        { text: '取消', color: '#666666' },
        { text: '确认清空', color: '#D93026' }
      ]
    });
    if (res.index !== 1) {
      return;
    }
    try {
      await clearPendingMessages(context);
    } catch (_) {
    }
    this.refreshMessageState();
  }

  private async clearInboundHistory(): Promise<void> {
    const context = this.hostContext();
    if (context === undefined) {
      return;
    }
    const res = await this.getUIContext().getPromptAction().showDialog({
      title: '确认清空接收记录',
      message: '清空后所有已接收的电脑消息记录将被删除，且无法恢复。',
      buttons: [
        { text: '取消', color: '#666666' },
        { text: '确认清空', color: '#D93026' }
      ]
    });
    if (res.index !== 1) {
      return;
    }
    try {
      await clearInboundComputerMessages(context);
    } catch (_) {
    }
    this.refreshMessageState();
  }

  private async copyTextToSystemPasteboard(content: string): Promise<void> {
    if (content.length === 0) {
      return;
    }
    try {
      const pasteData = pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, content);
      const prop: pasteboard.PasteDataProperty = pasteData.getProperty();
      prop.shareOption = pasteboard.ShareOption.LOCALDEVICE;
      pasteData.setProperty(prop);
      await pasteboard.getSystemPasteboard().setData(pasteData);
      markAppPasteboardWrite(this.hostContext(), content);
      this.getUIContext().getPromptAction().showToast({ message: '已复制到手机剪贴板', duration: 2000 });
    } catch (_) {
      this.getUIContext().getPromptAction().showToast({ message: '复制失败，请重试', duration: 2000 });
    }
  }

  private pairedEndpoint(): string {
    return this.savedPairing !== undefined ? `${this.savedPairing.address}:${this.savedPairing.port}` : '';
  }

  private requestScreenShare(): void {
    const context = this.hostContext();
    if (context === undefined) {
      this.shareReason = '应用上下文未就绪，请稍后重试。';
      return;
    }
    ScreenShareSessionManager.shared().startSession(context as common.UIAbilityContext).catch(() => {
    });
  }

  private stopScreenShare(): void {
    ScreenShareSessionManager.shared().stopSession().catch(() => {
    });
  }

  private pairedDeviceId(): string {
    return this.savedPairing !== undefined ? this.savedPairing.deviceId : '';
  }

  private openRoute(route: string): void {
    if (route === 'ScanConfirm') {
      this.navStack.pushPathByName('PairAndUpload', '');
      return;
    }
    this.navStack.pushPathByName(route, '');
  }

  private async handlePasteSuccess(): Promise<void> {
    try {
      const sysBoard = pasteboard.getSystemPasteboard();
      const data = await sysBoard.getData();
      const text = data.getPrimaryText() ?? '';
      if (text.trim().length > 0) {
        const kind = classifyTextOrLink(text);
        this.draft = {
          kind: kind,
          title: kind === 'link' ? '剪贴板链接' : '剪贴板文本',
          content: text,
          sizeText: `${text.length} 字符`,
          sourceLabel: '系统剪贴板',
          sendStatus: 'ready',
          statusMessage: '已读取剪贴板草稿，请核对内容后点「确认发送」。'
        };
      } else {
        this.draft = {
          kind: this.draft.kind,
          title: this.draft.title,
          content: this.draft.content,
          sizeText: this.draft.sizeText,
          sourceLabel: this.draft.sourceLabel,
          sendStatus: 'empty',
          statusMessage: '剪贴板为空，可直接在下方手工输入草稿。'
        };
      }
    } catch (_) {
      this.draft = {
        kind: this.draft.kind,
        title: this.draft.title,
        content: this.draft.content,
        sizeText: this.draft.sizeText,
        sourceLabel: this.draft.sourceLabel,
        sendStatus: 'empty',
        statusMessage: '未能读取剪贴板，可直接在下方手工输入草稿。'
      };
    }
  }

  private async handleSendDraft(): Promise<void> {
    if (this.draft.content.trim().length === 0) {
      this.draft.sendStatus = 'empty';
      this.draft.statusMessage = '草稿为空，请先粘贴或手工输入内容。';
      return;
    }
    if (this.savedPairing === undefined) {
      this.draft.sendStatus = 'failed';
      this.draft.statusMessage = '尚未配对电脑，请先完成扫码配对。';
      return;
    }
    if (this.draft.sendStatus === 'sending') {
      return;
    }
    const context = this.hostContext();
    if (context === undefined) {
      this.draft.sendStatus = 'failed';
      this.draft.statusMessage = '应用上下文未就绪，请稍后重试。';
      return;
    }
    this.draft.sendStatus = 'sending';
    this.draft.statusMessage = '正在发送文本到电脑…';
    try {
      let pairing = await loadStoredPairingByDevice(this.savedPairing.deviceId);
      if (pairing === undefined) {
        pairing = await loadStoredPairing();
      }
      if (pairing === undefined) {
        this.draft.sendStatus = 'failed';
        this.draft.statusMessage = '配对信息已失效，请重新扫码配对后再发送。';
        return;
      }
      const outcome = await sendOrQueueMessage(context, pairing, this.draft.content, this.draft.title);
      this.draft.sendStatus = outcome.status;
      this.draft.statusMessage = outcome.statusMessage;
      this.pendingMessageCount = outcome.queuedCount;
      if (outcome.status === 'sent') {
        this.draft.content = '';
        this.getUIContext().getPromptAction().showToast({ message: '已发送到电脑收件箱', duration: 2000 });
      } else if (outcome.status === 'queued') {
        this.draft.content = '';
        this.refreshMessageState();
      }
    } catch (_) {
      this.draft.sendStatus = 'failed';
      this.draft.statusMessage = '发送文本失败，请稍后重试。';
    }
  }

  private async handleIncomingShare(payload: IncomingSharePayload): Promise<void> {
    if (payload.payloadType === 'text' || payload.payloadType === 'link') {
      this.draft = {
        kind: payload.payloadType,
        title: payload.title.length > 0 ? payload.title :
          (payload.payloadType === 'link' ? '系统分享链接' : '系统分享文本'),
        content: payload.textContent,
        sizeText: String(utf8ByteLength(payload.textContent)) + ' 字节',
        sourceLabel: '系统分享',
        sendStatus: 'ready',
        statusMessage: '已接收系统分享内容，请核对后点击「确认发送」。'
      };
      const names = this.navStack.getAllPathName();
      if (names.length === 0 || names[names.length - 1] !== 'SendConfirm') {
        this.navStack.pushPathByName('SendConfirm', '');
      }
      return;
    }
    if (payload.payloadType === 'file' && payload.fileUri.length > 0) {
      if (this.handlingShareFile) {
        this.getUIContext().getPromptAction().showToast({
          message: '正在处理上一份系统分享文件，请稍候…',
          duration: 2000
        });
        return;
      }
      this.handlingShareFile = true;
      try {
        const context = this.hostContext();
        let summary: SavedPairingSummary | undefined = undefined;
        try {
          summary = await loadPairingSummary();
        } catch (_) {
          summary = undefined;
        }
        if (context !== undefined && summary !== undefined) {
          const navigateToUploadPage = (replaceIfPresent: boolean): void => {
            const names = this.navStack.getAllPathName();
            const top = names.length > 0 ? names[names.length - 1] : '';
            if (replaceIfPresent && (top === 'PairAndUpload' || top === 'Diagnostics')) {
              this.navStack.replacePathByName('PairAndUpload', '', false);
            } else if (top !== 'PairAndUpload' && top !== 'Diagnostics') {
              this.navStack.pushPathByName('PairAndUpload', '');
            }
          };
          if (hasActiveUpload(summary.deviceId)) {
            navigateToUploadPage(false);
            this.getUIContext().getPromptAction().showToast({
              message: '当前有文件正在上传，请等待完成或先取消后再发送新分享',
              duration: 2800
            });
            return;
          }
          try {
            // 载入新分享文件前，尽力取消该设备滞留的非活动旧上传任务。
            try {
              const prevDraft = await loadUploadDraft(context, summary.deviceId);
              if (prevDraft !== undefined && prevDraft.createAttempted && !hasActiveUpload(summary.deviceId)) {
                await cancelUpload(prevDraft);
              }
            } catch (_) {
              // 旧任务取消失败不阻塞新分享文件的载入。
            }
            const uploadDraft = await prepareUpload(payload.fileUri, summary.deviceId);
            // 哈希计算耗时较长，落盘前再次复核是否已有进行中的上传，避免 TOCTOU 覆盖活动草稿。
            if (hasActiveUpload(summary.deviceId)) {
              navigateToUploadPage(false);
              this.getUIContext().getPromptAction().showToast({
                message: '当前有文件正在上传，请等待完成或先取消后再发送新分享',
                duration: 2800
              });
              return;
            }
            await saveUploadDraft(context, uploadDraft);
          } catch (_) {
            this.getUIContext().getPromptAction().showToast({ message: '无法读取分享的文件，请重试', duration: 2800 });
            return;
          }
          navigateToUploadPage(true);
          this.getUIContext().getPromptAction().showToast({
            message: '已载入系统分享文件，请点击「上传到 Windows」确认发送',
            duration: 2800
          });
        } else {
          const names = this.navStack.getAllPathName();
          if (names.length === 0 || names[names.length - 1] !== 'PairAndUpload') {
            this.navStack.pushPathByName('PairAndUpload', '');
          }
          this.getUIContext().getPromptAction().showToast({
            message: '请先与电脑完成配对后再发送分享文件',
            duration: 2800
          });
        }
      } finally {
        this.handlingShareFile = false;
      }
    }
  }

  private routeTitle(name: string): string {
    if (name === 'PairAndUpload') {
      return '配对与文件互传';
    }
    if (name === 'ReceiveShare') {
      return '接收电脑分享';
    }
    if (name === 'DeviceDetail') {
      return '设备详情';
    }
    if (name === 'SendConfirm') {
      return '发送确认';
    }
    if (name === 'ScreenShare') {
      return '共享屏幕';
    }
    if (name === 'Settings') {
      return '设置与隐私';
    }
    return '开发者与实验诊断';
  }

  @Builder
  TabBuilder(title: string, idx: number, testId: string) {
    Column({ space: 4 }) {
      Text(title)
        .fontSize(15)
        .fontWeight(this.currentTab === idx ? FontWeight.Bold : FontWeight.Normal)
        .fontColor(this.currentTab === idx ? '#0A59F7' : '#5B6777')
    }
    .id(testId)
    .width('100%')
    .height('100%')
    .justifyContent(FlexAlign.Center)
  }

  @Builder
  PageRouter(name: string) {
    NavDestination() {
      if (name === 'Diagnostics' || name === 'PairAndUpload') {
        DiagnosticsView({ pairingOnly: name === 'PairAndUpload' || !this.isDebug })
      } else {
        Scroll() {
          if (name === 'ReceiveShare') {
            ReceiveShareView({
              hasPairing: this.savedPairing !== undefined,
              pairedEndpoint: this.pairedEndpoint(),
              pairedDeviceId: this.pairedDeviceId(),
              onOpenPair: () => { this.openRoute('PairAndUpload'); },
              onRefreshPairing: () => { this.refreshSavedPairing(); }
            })
          } else if (name === 'DeviceDetail') {
            DeviceDetailView({
              hasPairing: this.savedPairing !== undefined,
              pairedEndpoint: this.pairedEndpoint(),
              pairedDeviceId: this.pairedDeviceId(),
              onOpenRoute: (r: string) => { this.openRoute(r); }
            })
          } else if (name === 'SendConfirm') {
            SendConfirmView({
              draft: this.draft,
              hasPairing: this.savedPairing !== undefined,
              pairedEndpoint: this.pairedEndpoint(),
              pairedDeviceId: this.pairedDeviceId(),
              pendingQueueCount: this.pendingMessageCount,
              inboundMessages: this.inboundMessages,
              clockSyncSummary: this.clockSyncText,
              onPasteSuccess: () => { this.handlePasteSuccess(); },
              onPasteDeny: () => {
                this.draft.statusMessage = '粘贴授权未通过，未读取剪贴板；可直接在下方手工输入草稿。';
              },
              onSendDraft: () => { this.handleSendDraft(); },
              onClearDraft: () => {
                this.draft = {
                  kind: 'empty', title: '', content: '', sizeText: '', sourceLabel: '',
                  sendStatus: 'empty', statusMessage: '草稿已清空。'
                };
              },
              onRetryQueue: () => { this.retryPendingQueue(); },
              onClearQueue: () => { this.clearPendingQueue(); },
              onCopyInbound: (content: string) => { this.copyTextToSystemPasteboard(content); },
              onClearInbound: () => { this.clearInboundHistory(); }
            })
          } else if (name === 'ScreenShare') {
            ScreenShareView({
              hasPairing: this.savedPairing !== undefined,
              pairedEndpoint: this.pairedEndpoint(),
              shareStatus: this.shareStatus,
              shareReason: this.shareReason,
              onRequestShare: () => {
                this.requestScreenShare();
              },
              onStopShare: () => {
                this.stopScreenShare();
              }
            })
          } else if (name === 'Settings') {
            SettingsPrivacyView({
              hasPairing: this.savedPairing !== undefined,
              pairedEndpoint: this.pairedEndpoint(),
              pairedDeviceId: this.pairedDeviceId(),
              onOpenPair: () => { this.openRoute('PairAndUpload'); },
              onOpenDiagnostics: () => { this.openRoute('Diagnostics'); }
            })
          }
        }
        .width('100%')
        .height('100%')
        .align(Alignment.Top)
      }
    }
    .title(this.routeTitle(name))
    .backgroundColor('#F5F7FB')
    .onShown(() => { this.refreshSavedPairing(); this.refreshMessageState(); })
  }

  build() {
    Stack({ alignContent: Alignment.Top }) {
      Navigation(this.navStack) {
      Column({ space: 8 }) {
        Row({ space: 8 }) {
          Image($r('app.media.app_icon'))
            .width(28)
            .height(28)
            .objectFit(ImageFit.Contain)
            .draggable(false)
          Text('鸿窗互联')
            .fontSize(22)
            .fontWeight(FontWeight.Bold)
            .fontColor('#182431')
          Blank()
          Button('设置')
            .id('open-settings')
            .fontSize(12)
            .height(30)
            .backgroundColor('#E6E8EB')
            .fontColor('#182431')
            .onClick(() => { this.openRoute('Settings'); })
        }
        .width('100%')
        .padding({ left: 16, right: 16, top: 12 })

        if (this.noticeVisible) {
          Column() {
            Row({ space: 10 }) {
              Text(this.noticeMessage)
                .id('connection-notice-text')
                .fontSize(13)
                .fontColor(this.noticeColor())
                .fontWeight(FontWeight.Medium)
                .layoutWeight(1)
              Button('关闭')
                .id('connection-notice-dismiss')
                .fontSize(12)
                .height(26)
                .backgroundColor('#FFFFFF')
                .fontColor(this.noticeColor())
                .onClick(() => { this.dismissConnectionNotice(); })
            }
            .id('connection-notice-banner')
            .width('100%')
            .padding({ left: 14, right: 12, top: 10, bottom: 10 })
            .borderRadius(10)
            .backgroundColor(this.noticeBackground())
            .border({ width: 1, color: this.noticeColor() })
          }
          .width('100%')
          .padding({ left: 16, right: 16, top: 4 })
        }

        Tabs({ barPosition: BarPosition.End, index: this.currentTab }) {
          TabContent() {
            Scroll() {
              DevicesTabView({
                hasPairing: this.savedPairing !== undefined,
                pairedEndpoint: this.pairedEndpoint(),
                pairedDeviceId: this.pairedDeviceId(),
                onOpenRoute: (r: string) => { this.openRoute(r); },
                onRefreshPairing: () => { this.refreshSavedPairing(); }
              })
            }
            .width('100%')
            .height('100%')
            .align(Alignment.Top)
          }
          .tabBar(this.TabBuilder('设备', 0, 'tab-devices'))

          TabContent() {
            Scroll() {
              TransfersTabView({
                hasPairing: this.savedPairing !== undefined,
                pairedEndpoint: this.pairedEndpoint(),
                onOpenRoute: (r: string) => { this.openRoute(r); }
              })
            }
            .width('100%')
            .height('100%')
            .align(Alignment.Top)
          }
          .tabBar(this.TabBuilder('传输', 1, 'tab-transfers'))
        }
        .layoutWeight(1)
        .onChange((idx: number) => {
          this.currentTab = idx;
          if (idx === 0) {
            this.refreshSavedPairing();
          }
        })
      }
      .width('100%')
      .height('100%')
      .backgroundColor('#F5F7FB')
    }
    .mode(NavigationMode.Stack)
    .hideTitleBar(true)
    .onNavBarStateChange((isVisible: boolean) => { if (isVisible) { this.refreshSavedPairing(); } })
    .navDestination(this.PageRouter)

      if (this.clipboardPrompt.visible) {
        Stack({ alignContent: Alignment.Bottom }) {
          Column()
            .width('100%')
            .height('100%')
            .backgroundColor('#66000000')
            .onClick(() => {
              this.cancelClipboardModal();
            })

          Column() {
            Column({ space: 18 }) {
              Text('检测到新复制文本，是否发送到您的' +
                (this.clipboardPrompt.isDefaultTarget === true ? '默认电脑 ' : '已配对电脑 ') +
                this.clipboardPrompt.targetDeviceName)
                .id('foreground-clipboard-modal-title')
                .fontSize(15)
                .fontWeight(FontWeight.Medium)
                .fontColor('#182431')
                .lineHeight(22)
                .width('100%')

              Row({ space: 12 }) {
                Button('取消 (' + String(this.clipboardCountdownSec) + 's)')
                  .id('foreground-clipboard-dismiss')
                  .layoutWeight(1)
                  .height(40)
                  .fontSize(15)
                  .backgroundColor('#F0F2F5')
                  .fontColor('#182431')
                  .onClick(() => {
                    this.cancelClipboardModal();
                  })

                Column() {
                  PasteButton({ icon: PasteIconStyle.LINES, text: PasteDescription.PASTE, buttonType: ButtonType.Capsule })
                    .id('foreground-clipboard-quick-send')
                    .width('100%')
                    .height(40)
                    .fontSize(15)
                    .backgroundColor('#0A59F7')
                    .fontColor('#FFFFFF')
                    .onClick((_event: ClickEvent, result: PasteButtonOnClickResult) => {
                      if (result === PasteButtonOnClickResult.SUCCESS) {
                        const targetId = this.clipboardPrompt.targetDeviceId;
                        const targetName = this.clipboardPrompt.targetDeviceName;
                        const count = this.clipboardPrompt.changeCount;
                        this.clearClipboardCountdownTimer();
                        const ctx = this.hostContext();
                        if (ctx !== undefined) {
                          confirmForegroundClipboardQuickSend(ctx, targetId, targetName, count).catch(() => {});
                        }
                      } else {
                        this.getUIContext().getPromptAction().showToast({ message: '未获剪贴板临时授权', duration: 2000 });
                      }
                    })
                }
                .layoutWeight(1)
              }
              .width('100%')
            }
            .width('100%')
            .padding(20)
            .borderRadius(20)
            .backgroundColor('#FFFFFF')
            .shadow({ radius: 24, color: '#33000000', offsetX: 0, offsetY: 8 })
          }
          .width('100%')
          .padding({ left: 16, right: 16, bottom: 24 })
        }
        .width('100%')
        .height('100%')
        .zIndex(100)
      }
    }
  }
}
