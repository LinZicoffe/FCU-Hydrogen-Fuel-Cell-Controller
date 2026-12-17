using System;
using System.Windows.Media;
using FCU_氢燃料电池控.Helpers;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.ViewModels;

namespace FCU_氢燃料电池控
{
    public partial class MainWindow
    {
        private volatile int _monitoringEpoch;
        private long? _lastStackInfoAt;
        private long? _lastLoadStatusAt;
        /// <summary>最近一次 0xF2 上报的拉载状态码；0 表示尚未上报或未开始，断线、换目标后复位。</summary>
        private byte _lastLoadState;
        private string? _stackInfoError;
        private string? _loadStatusError;
        /// <summary>0xF2 超过这个时间没有更新就视为过期（拉载进行中固件每 500ms 上报一次）。</summary>
        private const int LoadDataStaleAfterMs = 3000;
        private long StackDataStaleAfterMs => Math.Max(3000, (long)(_pollingTimer?.Interval.TotalMilliseconds ?? 500) * 3);

        /* ================ [偏差验证辅助] DCDC 电流显示侧修正 (2026-11-12, 仅显示不下发) ================
         * 现场现象: 输出电流显示较实测小 0.1A; 输入电流 DAC 1A 实测 1.4A、显示 1.1~1.2A。
         * 本辅助用于逐板核对偏差一致性: 原始值显示不动, 修正后 = 原始 + 输入偏差。
         * 触发: VM 两个电流属性 PropertyChanged(0x87 刷新/断线 "--") 与偏差输入框 TextChanged。 */

        /// <summary>初始化偏差验证辅助: 订阅 VM 电流属性变更与偏差输入, 并刷新一次初始值。</summary>
        private void InitializeDcdcCurrentOffsetAid()
        {
            _viewModel!.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName is nameof(MainViewModel.DCDCInputCurrent) or
                    nameof(MainViewModel.DCDCOutputCurrent))
                {
                    UpdateDcdcCurrentOffsetAid();
                }
            };
            tbx_DCDCInputCurrentOffset.TextChanged += (_, _) => UpdateDcdcCurrentOffsetAid();
            tbx_DCDCOutputCurrentOffset.TextChanged += (_, _) => UpdateDcdcCurrentOffsetAid();
            UpdateDcdcCurrentOffsetAid();
        }

        private void UpdateDcdcCurrentOffsetAid()
        {
            tbk_DCDCInputCurrentAdjusted.Text =
                ApplyCurrentOffsetDisplay(_viewModel!.DCDCInputCurrent, tbx_DCDCInputCurrentOffset.Text, "F2");
            tbk_DCDCOutputCurrentAdjusted.Text =
                ApplyCurrentOffsetDisplay(_viewModel!.DCDCOutputCurrent, tbx_DCDCOutputCurrentOffset.Text, "F1");
        }

        /// <summary>修正后 = 原始 + 偏差，小数位与原始值一致。原始不可解析 ("--"/断线) → 修正后同步 "--";
        /// 偏差输入为空或非法 → 按 0 处理 (原始值照常透出)。</summary>
        private static string ApplyCurrentOffsetDisplay(string original, string offsetText, string format)
        {
            if (!TryParseDisplayNumber(original, out double originalValue))
                return "--";
            double offset = TryParseDisplayNumber(offsetText, out double parsedOffset) ? parsedOffset : 0;
            return (originalValue + offset).ToString(format);
        }

        private static bool TryParseDisplayNumber(string text, out double value) =>
            double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value) ||
            double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out value);

        private bool IsCurrentTelemetry(byte[] frame, int epoch) =>
            epoch == _monitoringEpoch && _isSerialOpen && !_blUpgradeMode && !_upgradePrecheckMode &&
            SerialPortHelper.TryParseDeviceAddress(GetDeviceAddress(), out byte address, showError: false) &&
            frame.Length >= 7 && frame[2] == address;

        // 串口接收与界面执行之间可能切换目标，必须在回调执行时复核会话。
        private void MarshalCurrentTargetResponse(byte[] frame, byte function, int dataLength, int epoch, Action action)
        {
            MarshalRxToUi(() =>
            {
                if (!IsCurrentTelemetry(frame, epoch) ||
                    !FirmwareMainProtocol.IsResponse(frame, frame[2], function, dataLength)) return;
                action();
            });
        }

        private void ResetMonitoring()
        {
            _monitoringEpoch++;
            _awaitingStackInfo = false;
            _stackInfoResponseMissing = false;
            _stackInfoMissCount = 0;
            _diagProbePending = false;
            _diagDoneForConnection = false;
            StopStackInfoLinkDiagnosis();
            _lastStackInfoAt = _lastLoadStatusAt = null;
            _lastLoadState = 0;
            _stackInfoError = _loadStatusError = null;
            if (_viewModel != null)
            {
                _viewModel.StackState = _viewModel.HighPressure = _viewModel.LowPressure = "--";
                _viewModel.HydrogenValveState = _viewModel.DrainValveState = "--";
                _viewModel.DCDCInputVoltage = _viewModel.DCDCInputCurrent = "--";
                _viewModel.DCDCOutputVoltage = _viewModel.DCDCOutputCurrent = "--";
                _viewModel.FanSpeed = _viewModel.Fan2EstimatedSpeed = "--";
                _viewModel.StackTemperature = _viewModel.FCUTemperature = "--";
                _viewModel.RunTime = _viewModel.FaultCode = "--";
            }
            _currentInputVoltage = _currentInputCurrent = 0;
            tbk_LoadState.Text = tbk_LoadCurrentSequence.Text = tbk_LoadCurrentCurrent.Text = "--";
            tbk_LoadTargetCurrent.Text = tbk_LoadCurrentVoltage.Text = tbk_LoadCurrentPower.Text = "--";
            tbk_LoadMaxPower.Text = tbk_LoadLockCurrent.Text = "--";
            tbk_LoadState.Foreground = Brushes.Gray;
            RenderMonitoringStatus();
        }

        private void RenderMonitoringStatus()
        {
            if (tbk_StackDataStatus == null || tbk_LoadDataStatus == null) return;
            long now = Environment.TickCount64;
            string Describe(long? at, string? error, long staleAfter)
            {
                if (!_isSerialOpen) return "未连接，等待设备数据";
                if (error != null) return error + "；保留最近有效读数";
                if (!at.HasValue) return "尚未收到当前设备的有效数据";
                long age = Math.Max(0, now - at.Value);
                return age > staleAfter
                    ? $"数据已过期（{age / 1000.0:F1}秒未更新），当前为上次读数"
                    : $"最近有效数据：{age / 1000.0:F1}秒前";
            }
            long stackLimit = StackDataStaleAfterMs;
            tbk_StackDataStatus.Text = Describe(_lastStackInfoAt, _stackInfoError, stackLimit);
            tbk_LoadDataStatus.Text = Describe(_lastLoadStatusAt, _loadStatusError, LoadDataStaleAfterMs);
            tbk_StackDataStatus.Foreground = _stackInfoError != null ||
                (_lastStackInfoAt.HasValue && now - _lastStackInfoAt.Value > stackLimit) ? Brushes.DarkOrange : Brushes.Gray;
            tbk_LoadDataStatus.Foreground = _loadStatusError != null ||
                (_lastLoadStatusAt.HasValue && now - _lastLoadStatusAt.Value > LoadDataStaleAfterMs) ? Brushes.DarkOrange : Brushes.Gray;
        }
    }
}
