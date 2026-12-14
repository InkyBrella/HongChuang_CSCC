/**
 * @file 上传面板组件：承载文件选择与断点续传的交互状态。
 * 负责从本地恢复未完成草稿、重选原文件核验、上传/继续上传/取消的
 * 按钮可用性控制，以及 Windows 已确认偏移量的进度展示。
 */
import { picker } from '@kit.CoreFileKit';
import { cancelUpload, sendUpload } from './UploadClient';
import { loadUploadDraft, saveUploadDraft } from './UploadDraftStore';
import { prepareUpload, resumeUploadFromReselectedFile, UploadDraft } from './UploadFile';

/** 上传面板：以 draft / attempted / offsetKnown 等状态驱动断点续传交互与进度展示。 */
@Component
export struct UploadPanel {
  @Prop @Watch('restoreSelection') deviceId: string = '';
  @Prop pairingBusy: boolean = false;
  @Link working: boolean;
  @State private draft: UploadDraft | undefined = undefined;
  @State private status: string = '';
  @State private confirmed: number = 0;
  @State private attempted: boolean = false;
  @State private restoring: boolean = true;
  @State private offsetKnown: boolean = true;

  aboutToAppear(): void {
    this.restoreSelection();
  }

  /** 设备切换或组件出现时，从本地恢复该设备的未完成上传草稿。 */
  private async restoreSelection(): Promise<void> {
    this.clearSelection();
    this.restoring = true;
    const requestedDevice = this.deviceId;
    try {
      const context = this.getUIContext().getHostContext();
      if (context === undefined) {
        return;
      }
      const stored = await loadUploadDraft(context, requestedDevice);
      if (this.deviceId === requestedDevice && stored !== undefined) {
        this.draft = stored;
        this.attempted = stored.createAttempted;
        this.offsetKnown = !stored.createAttempted;
        this.status = '已恢复上传任务。可继续上传，或重新选择原文件。';
      }
    } catch (_) {
      if (this.deviceId === requestedDevice) {
        this.status = '暂时无法读取上次的上传任务。';
      }
    } finally {
      if (this.deviceId === requestedDevice) {
        this.restoring = false;
      }
    }
  }

  private clearSelection(): void {
    this.draft = undefined;
    this.status = '';
    this.confirmed = 0;
    this.attempted = false;
    this.offsetKnown = true;
  }

  /** 选择新文件，或重选原文件：重选时先快速核验一致以沿用原断点任务。 */
  private async chooseFile(original?: UploadDraft): Promise<void> {
    const context = this.getUIContext().getHostContext();
    if (this.working || this.pairingBusy || this.restoring || context === undefined) {
      return;
    }
    this.working = true;
    this.status = '';
    try {
      const selection = new picker.DocumentSelectOptions();
      selection.maxSelectNumber = 1;
      const selected = await new picker.DocumentViewPicker(context).select(selection);
      if (selected.length === 0) {
        return;
      }
      if (original !== undefined) {
        this.status = '正在核验原文件…';
        const restored = await resumeUploadFromReselectedFile(selected[0], original);
        await saveUploadDraft(context, restored);
        this.draft = restored;
        this.status = '已验证原文件，可直接从断点继续上传。';
      } else {
        if (this.draft !== undefined && this.draft.createAttempted) {
          // 覆盖旧草稿前先尽力通知电脑取消旧任务，避免远端滞留。
          try {
            await cancelUpload(this.draft);
          } catch (_) {
            // 取消失败不阻塞新文件选择流程。
          }
        }
        this.status = '正在计算文件 SHA-256…';
        const selectedDraft = await prepareUpload(selected[0], this.deviceId);
        await saveUploadDraft(context, selectedDraft);
        this.draft = selectedDraft;
        this.status = '';
      }
    } catch (err) {
      if (original !== undefined && err instanceof Error && err.message.length > 0) {
        this.status = err.message;
      } else {
        this.status = '无法读取所选文件。请选择可访问且不超过 8 GiB 的本地文件。';
      }
    } finally {
      this.working = false;
    }
  }

  /** 发起或继续上传，完成后清除本地草稿并展示 Windows 落盘结果。 */
  private async startUpload(): Promise<void> {
    const draft = this.draft;
    const context = this.getUIContext().getHostContext();
    if (draft === undefined || this.working || this.pairingBusy || this.restoring || context === undefined) {
      return;
    }
    this.working = true;
    this.attempted = true;
    this.status = '正在上传…';
    try {
      const name = await sendUpload(draft, (offset: number) => {
        this.confirmed = offset;
        this.offsetKnown = true;
      }, async () => { await saveUploadDraft(context, draft); }, context.applicationInfo.debug, context);
      await saveUploadDraft(context, undefined, draft.deviceId);
      this.clearSelection();
      this.status = `Windows 已校验并保存 ${name}。`;
    } catch (error) {
      this.status = (error as Error).message || '上传中断，可重试。';
    } finally {
      this.working = false;
    }
  }

  /** 取消远端上传任务并清除本地草稿。 */
  private async discardUpload(): Promise<void> {
    const draft = this.draft;
    const context = this.getUIContext().getHostContext();
    if (draft === undefined || this.working || this.pairingBusy || this.restoring || context === undefined) {
      return;
    }
    this.working = true;
    try {
      await cancelUpload(draft);
      await saveUploadDraft(context, undefined, draft.deviceId);
      this.clearSelection();
      this.status = '已取消上传。';
    } catch (error) {
      this.status = (error as Error).message || '暂时无法取消上传，请重试。';
    } finally {
      this.working = false;
    }
  }

  build() {
    Column({ space: 10 }) {
      if (this.draft === undefined) {
        Button('选择上传文件')
          .id('upload-choose')
          .enabled(!this.working && !this.pairingBusy && !this.restoring)
          .onClick(() => { this.chooseFile(); })
      } else {
        Text(this.draft.metadata.fileName)
          .id('upload-file-name')
          .fontWeight(FontWeight.Medium)
        Text(this.offsetKnown ? `Windows 已确认 ${this.confirmed} / ${this.draft.metadata.size} 字节` :
          '继续上传时会查询 Windows 的确认进度。')
          .id('upload-progress')
        Row({ space: 12 }) {
          Button(this.attempted ? '继续上传' : '上传到 Windows')
            .id('upload-send')
            .enabled(!this.working && !this.pairingBusy)
            .onClick(() => { this.startUpload(); })
          Button('取消上传')
            .id('upload-cancel')
            .enabled(!this.working && !this.pairingBusy)
            .onClick(() => { this.discardUpload(); })
        }
        if (this.attempted) {
          Button('重新选择原文件')
            .id('upload-reselect')
            .enabled(!this.working && !this.pairingBusy)
            .onClick(() => { this.chooseFile(this.draft); })
        }
      }
      if (this.status.length > 0) {
        Text(this.status)
          .id('upload-status')
      }
    }
    .width('100%')
    .alignItems(HorizontalAlign.Start)
  }
}
