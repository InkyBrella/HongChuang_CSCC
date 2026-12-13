/**
 * @file 后台传输保活服务。
 * 维护应用前后台状态标记，并在大文件上传/下载进行期间按需启动
 * 数据传输类长时任务与节流进度通知，防止应用退后台后被系统冻结。
 */
import { common, wantAgent, WantAgent } from '@kit.AbilityKit';
import { backgroundTaskManager } from '@kit.BackgroundTasksKit';
import { notificationManager } from '@kit.NotificationKit';
import { hilog } from '@kit.PerformanceAnalysisKit';

/** 传输保活使用的固定通知 ID。 */
const transferNotificationId: number = 2026;

/** 日志输出域。 */
const logDomain: number = 0x0226;

/** 日志标签。 */
const logTag: string = 'HclBgTransfer';

/** 应用是否处于后台。 */
let appInBackground: boolean = false;

/** 当前正在进行的传输任务数量。 */
let activeTransferTasks: number = 0;

/** 数据传输长时任务是否已启动。 */
let bgRunningStarted: boolean = false;

/** 是否已尝试过一次通知授权请求（无论成败仅尝试一次）。 */
let notificationPermissionPrompted: boolean = false;

/** 上一次进度通知发布时间（毫秒时间戳）。 */
let lastProgressNotifyMs: number = 0;

/**
 * 更新应用前后台状态标记。
 *
 * @param inBackground 是否处于后台
 */
export function setAbilityInBackground(inBackground: boolean): void {
  appInBackground = inBackground;
}

/**
 * 查询应用是否处于后台。
 *
 * @returns 后台标记
 */
export function isAbilityInBackground(): boolean {
  return appInBackground;
}

/**
 * 开始一次传输保活周期：登记传输任务计数，按需请求通知授权、
 * 启动数据传输长时任务，并立即发布一条初始进度通知。
 *
 * @param context 应用上下文
 * @param title 通知标题
 * @param detail 通知正文
 */
export async function beginTransferKeepAlive(context: common.Context, title: string,
  detail: string): Promise<void> {
  activeTransferTasks += 1;
  if (!notificationPermissionPrompted) {
    notificationPermissionPrompted = true;
    try {
      await notificationManager.requestEnableNotification(context as common.UIAbilityContext);
    } catch (_) {
    }
  }
  if (!bgRunningStarted) {
    try {
      const info: wantAgent.WantAgentInfo = {
        wants: [{ bundleName: 'com.example.hongchuanglink', abilityName: 'EntryAbility' }],
        actionType: wantAgent.OperationType.START_ABILITY,
        requestCode: 0,
        actionFlags: [wantAgent.WantAgentFlags.UPDATE_PRESENT_FLAG]
      };
      const agent: WantAgent = await wantAgent.getWantAgent(info);
      await backgroundTaskManager.startBackgroundRunning(context,
        backgroundTaskManager.BackgroundMode.DATA_TRANSFER, agent);
      bgRunningStarted = true;
    } catch (error) {
      const message = error instanceof Error ? error.message : '未知错误';
      hilog.warn(logDomain, logTag, '启动数据传输长时任务失败: %{public}s', message);
    }
  }
  await updateTransferKeepAliveProgress(title, detail, true);
}

/**
 * 发布（或节流更新）传输保活进度通知。
 * 非 force 调用将按 800 毫秒间隔节流。
 *
 * @param title 通知标题
 * @param detail 通知正文
 * @param force 是否跳过节流强制发布
 */
export async function updateTransferKeepAliveProgress(title: string, detail: string,
  force: boolean = false): Promise<void> {
  if (activeTransferTasks <= 0) {
    return;
  }
  const now = Date.now();
  if (!force && now - lastProgressNotifyMs < 800) {
    return;
  }
  lastProgressNotifyMs = now;
  const request: notificationManager.NotificationRequest = {
    id: transferNotificationId,
    content: {
      notificationContentType: notificationManager.ContentType.NOTIFICATION_CONTENT_BASIC_TEXT,
      normal: {
        title: title,
        text: detail
      }
    }
  };
  try {
    await notificationManager.publish(request);
  } catch (_) {
  }
}

/**
 * 结束一次传输保活周期：递减任务计数，最后一个任务结束时
 * 停止长时任务并撤销保活通知。
 *
 * @param context 应用上下文
 */
export async function endTransferKeepAlive(context: common.Context): Promise<void> {
  if (activeTransferTasks > 0) {
    activeTransferTasks -= 1;
  }
  if (activeTransferTasks === 0) {
    if (bgRunningStarted) {
      bgRunningStarted = false;
      try {
        await backgroundTaskManager.stopBackgroundRunning(context);
      } catch (_) {
      }
    }
    try {
      await notificationManager.cancel(transferNotificationId);
    } catch (_) {
    }
  }
}
