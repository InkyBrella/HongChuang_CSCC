import { AbilityConstant, UIAbility, Want } from '@kit.AbilityKit';
import { window } from '@kit.ArkUI';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { setPairingFilesDir } from '../pairing/PairingAsset';
import { setAbilityInBackground } from '../services/BackgroundTransferService';
import { stopDiscoveryResponder, suspendControlForBackground } from '../services/DiscoveryUiBridge';
import { captureIncomingShareWant, notifyAbilityForeground } from '../services/SystemShareBridge';

export default class EntryAbility extends UIAbility {
  onCreate(want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    setPairingFilesDir(this.context.filesDir);
    setAbilityInBackground(false);
    captureIncomingShareWant(want).catch(() => {});
  }

  onNewWant(want: Want, _launchParam: AbilityConstant.LaunchParam): void {
    setPairingFilesDir(this.context.filesDir);
    setAbilityInBackground(false);
    captureIncomingShareWant(want).catch(() => {});
  }

  onForeground(): void {
    setAbilityInBackground(false);
    notifyAbilityForeground();
  }

  onBackground(): void {
    setAbilityInBackground(true);
    stopDiscoveryResponder();
    suspendControlForBackground();
  }

  onWindowStageCreate(windowStage: window.WindowStage): void {
    windowStage.loadContent('pages/Index', (error) => {
      if (error.code) {
        hilog.error(0x0000, 'HongChuangLink', 'Failed to load the home page: %{public}d', error.code);
      }
    });
  }
}
