/**
 * @file 后台长时任务协调服务。
 * 维护应用前后台状态标记，并统一协调文件传输（dataTransfer）与
 * 屏幕共享（audioRecording）两类长时任务的生命周期与节流进度通知，
 * 防止应用退后台后被系统冻结。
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

/** 当前正在进行的屏幕共享任务数量。 */
let activeScreenTasks: number = 0;

/** 长时任务是否已启动。 */
let bgRunningStarted: boolean = false;

/** 当前长时任务生效的模式列表序列化键。 */
let activeBgModesKey: string = '';

/** 当前长时任务通知使用的通知 ID。 */
let activeNotificationId: number = transferNotificationId;

/** 长时任务取消监听是否已注册。 */
let cancelListenerRegistered: boolean = false;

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
 * 按当前任务计数同步长时任务状态：
 * 无任务时停止长时任务；未启动时按模式数组启动；
 * 已启动但模式组合变化时更新模式列表。
 *
 * @param context 应用上下文
 */
async function syncBackgroundRunning(context: common.Context): Promise<void> {
  if (!cancelListenerRegistered) {
    cancelListenerRegistered = true;
    try {
      backgroundTaskManager.on('continuousTaskCancel',
        (_info: backgroundTaskManager.ContinuousTaskCancelInfo): void => {
          bgRunningStarted = false;
          activeBgModesKey = '';
          activeNotificationId = transferNotificationId;
        });
    } catch (_) {
      // 监听注册失败不影响长时任务的正常申请与释放。
    }
  }
  const modes: string[] = [];
  if (activeTransferTasks > 0) {
    modes.push('dataTransfer');
  }
  if (activeScreenTasks > 0) {
    modes.push('audioRecording');
  }
  if (modes.length === 0) {
    if (bgRunningStarted) {
      bgRunningStarted = false;
      activeBgModesKey = '';
      activeNotificationId = transferNotificationId;
      try {
        await backgroundTaskManager.stopBackgroundRunning(context);
      } catch (_) {
      }
    }
    return;
  }
  if (!bgRunningStarted) {
    let agent: WantAgent | undefined = undefined;
    try {
      const info: wantAgent.WantAgentInfo = {
        wants: [{ bundleName: 'com.example.hongchuanglink', abilityName: 'EntryAbility' }],
        actionType: wantAgent.OperationType.START_ABILITY,
        requestCode: 0,
        actionFlags: [wantAgent.WantAgentFlags.UPDATE_PRESENT_FLAG]
      };
      agent = await wantAgent.getWantAgent(info);
    } catch (_) {
      agent = undefined;
    }
    if (agent !== undefined) {
      try {
        const notify = await backgroundTaskManager.startBackgroundRunning(context, modes, agent);
        bgRunningStarted = true;
        activeBgModesKey = modes.join(',');
        if (notify !== undefined && typeof notify.notificationId === 'number' && notify.notificationId > 0) {
          activeNotificationId = notify.notificationId;
        }
      } catch (error) {
        const message = error instanceof Error ? error.message : '未知错误';
        hilog.warn(logDomain, logTag, '按模式数组启动长时任务失败，回退单模式: %{public}s', message);
        try {
          await backgroundTaskManager.startBackgroundRunning(context,
            activeScreenTasks > 0 ? backgroundTaskManager.BackgroundMode.AUDIO_RECORDING :
              backgroundTaskManager.BackgroundMode.DATA_TRANSFER, agent);
          bgRunningStarted = true;
          activeBgModesKey = modes.join(',');
        } catch (fallbackError) {
          const fallbackMessage = fallbackError instanceof Error ? fallbackError.message : '未知错误';
          hilog.warn(logDomain, logTag, '启动长时任务失败: %{public}s', fallbackMessage);
        }
      }
    }
    return;
  }
  if (modes.join(',') !== activeBgModesKey) {
    try {
      const notify = await backgroundTaskManager.updateBackgroundRunning(context, modes);
      activeBgModesKey = modes.join(',');
      if (notify !== undefined && typeof notify.notificationId === 'number' && notify.notificationId > 0) {
        activeNotificationId = notify.notificationId;
      }
    } catch (error) {
      const message = error instanceof Error ? error.message : '未知错误';
      hilog.warn(logDomain, logTag, '更新长时任务模式失败: %{public}s', message);
    }
  }
}

/**
 * 开始一次传输保活周期：登记传输任务计数，按需请求通知授权、
 * 同步长时任务状态，并立即发布一条初始进度通知。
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
  await syncBackgroundRunning(context);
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
    id: activeNotificationId,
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
 * 同步停止长时任务并按需撤销保活通知。
 *
 * @param context 应用上下文
 */
export async function endTransferKeepAlive(context: common.Context): Promise<void> {
  if (activeTransferTasks > 0) {
    activeTransferTasks -= 1;
  }
  if (activeTransferTasks === 0) {
    const prevNotifyId = activeNotificationId;
    await syncBackgroundRunning(context);
    if (prevNotifyId === transferNotificationId) {
      try {
        await notificationManager.cancel(transferNotificationId);
      } catch (_) {
      }
    }
  }
}

/**
 * 开始一次屏幕共享保活周期：登记屏幕任务计数并同步长时任务状态。
 *
 * @param context 应用上下文
 */
export async function beginScreenKeepAlive(context: common.Context): Promise<void> {
  activeScreenTasks += 1;
  await syncBackgroundRunning(context);
}

/**
 * 结束一次屏幕共享保活周期：递减屏幕任务计数并同步长时任务状态。
 *
 * @param context 应用上下文
 */
export async function endScreenKeepAlive(context: common.Context): Promise<void> {
  if (activeScreenTasks > 0) {
    activeScreenTasks -= 1;
  }
  await syncBackgroundRunning(context);
}
