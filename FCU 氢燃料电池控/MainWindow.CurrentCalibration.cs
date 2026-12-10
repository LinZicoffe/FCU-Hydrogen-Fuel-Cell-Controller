using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FCU_氢燃料电池控.Helpers;
using FCU_氢燃料电池控.Models;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.Services;

namespace FCU_氢燃料电池控
{
    public partial class MainWindow
    {
        private CurrentCalibrationSession? _currentCalibration;
        private CurrentCalibrationSession? _feedbackCalibration;

        // 0x0302与0x0303共用串行租约和0x82应答：任一组忙或仍处迟到应答窗口，都按标定区占用处理。
        private bool CalibrationBusy => _currentCalibration?.IsBusy == true || _feedbackCalibration?.IsBusy == true;
        private bool CalibrationMayHaveLateAck => _currentCalibration?.MayHaveLateAck == true || _feedbackCalibration?.MayHaveLateAck == true;
        private bool CalibrationBlocks(byte[] frame) => _currentCalibration?.Blocks(frame) == true || _feedbackCalibration?.Blocks(frame) == true;

        private void BeginCurrentCalibration(bool write) => BeginCalibration(_currentCalibration, tbx_CurrentCalibrationK, tbx_CurrentCalibrationB, write);
        private void BeginFeedbackCalibration(bool write) => BeginCalibration(_feedbackCalibration, tbx_FeedbackCalibrationK, tbx_FeedbackCalibrationB, write);

        private void btn_ReadCurrentCalibration_Click(object sender, RoutedEventArgs e) => BeginCurrentCalibration(false);
        private void btn_WriteCurrentCalibration_Click(object sender, RoutedEventArgs e) => BeginCurrentCalibration(true);
        private void btn_ReadFeedbackCalibration_Click(object sender, RoutedEventArgs e) => BeginFeedbackCalibration(false);
        private void btn_WriteFeedbackCalibration_Click(object sender, RoutedEventArgs e) => BeginFeedbackCalibration(true);

        private void BeginCalibration(CurrentCalibrationSession? session, TextBox kBox, TextBox bBox, bool write)
        {
            if (session == null) return;
            void Reject(string reason) { session.ReportRejection(reason); RenderCalibrations(); }
            if (!_isSerialOpen || _blUpgradeMode || _upgradePrecheckMode || FirmwareUpgradeView.IsBusy)
            { Reject("请先连接FCU并等待固件升级操作结束"); return; }
            // 两组标定共用通道与0x82应答：本组忙或另一组仍在等待响应时都不再发起新事务，并指明是哪一组占用。
            if (CalibrationBusy)
            { Reject(session.IsBusy ? "本组标定正在等待响应，请稍候" : "另一组标定正在等待响应，请稍候再操作"); return; }
            if (_standbyPeriod?.IsBusy == true || _parameterWrite?.IsBusy == true ||
                (write && CalibrationMayHaveLateAck) || _standbyPeriod?.MayHaveLateAck == true ||
                _parameterWrite?.MayHaveLateAck == true || _bmsCache?.Waiting == true ||
                _ordinaryQueries?.IsBusy == true || _ordinaryQueries?.MayHaveLateReply == true ||
                _awaitingStackInfo || _bmsService?.IsBusy == true || _bmsBusExchangeInProgress || _bmsReturnInFlight ||
                ManualControlBusy || ManualControlQuiet || _pendingSocWrite != null ||
                _pendingSocReadDeviceAddress.HasValue || _pendingFanManualEnable.HasValue || _pendingSecondMosWrite != null ||
                _diagProbePending || Environment.TickCount64 - _lastSharedSetAt < ProtocolConstants.SharedResponseWindowMs)
            { Reject($"其他指令正在等待响应，请稍候再操作{session.Name}"); return; }
            if (!SerialPortHelper.TryParseDeviceAddress(GetDeviceAddress(), out byte address, showError: false))
            { Reject("FCU设备地址无效"); return; }
            CurrentCalibration? values = null;
            if (write)
            {
                if (!float.TryParse(kBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float k) ||
                    !float.TryParse(bBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float b) ||
                    !float.IsFinite(k) || k <= 0 || !float.IsFinite(b))
                { Reject("k须为有限正数，b须为有限数（单位A）；请用小数点输入，支持科学计数法"); return; }
                // 界面按实际电流填写；1.5mΩ 模式下 b 须换算成下位机线上口径后再写入（k 不变）。
                values = InputShuntScale.ToWire(new CurrentCalibration(k, b));
            }
            // 标定期间暂停周期Modbus任务；底层租约同时拦截其他普通发送。
            _bmsService?.StopPolling();
            btn_StartBMSPolling.IsEnabled = true;
            btn_StopBMSPolling.IsEnabled = false;
            cbx_BMSPollingInterval.IsEnabled = true;
            if (write) session.Write(address, values!);
            else session.Read(address);
            RenderCalibrations();
        }

        private void RenderCurrentCalibration() => RenderCalibration(_currentCalibration, tbx_CurrentCalibrationK, tbx_CurrentCalibrationB,
            btn_ReadCurrentCalibration, btn_WriteCurrentCalibration, tbk_CurrentCalibrationStatus);
        private void RenderFeedbackCalibration() => RenderCalibration(_feedbackCalibration, tbx_FeedbackCalibrationK, tbx_FeedbackCalibrationB,
            btn_ReadFeedbackCalibration, btn_WriteFeedbackCalibration, tbk_FeedbackCalibrationStatus);
        private void RenderCalibrations() { RenderCurrentCalibration(); RenderFeedbackCalibration(); }

        private static void RenderCalibration(CurrentCalibrationSession? session, TextBox kBox, TextBox bBox,
            Button read, Button write, TextBlock status)
        {
            if (session == null) return;
            status.Text = session.Status;
            bool editable = !session.IsBusy;
            read.IsEnabled = editable;
            write.IsEnabled = editable;
            kBox.IsEnabled = editable;
            bBox.IsEnabled = editable;
        }

        private void ReceiveCurrentCalibration(byte[] frame, int epoch) =>
            ReceiveCalibration(_currentCalibration, tbx_CurrentCalibrationK, tbx_CurrentCalibrationB, frame, epoch);
        private void ReceiveFeedbackCalibration(byte[] frame, int epoch) =>
            ReceiveCalibration(_feedbackCalibration, tbx_FeedbackCalibrationK, tbx_FeedbackCalibrationB, frame, epoch);

        private void ReceiveCalibration(CurrentCalibrationSession? session, TextBox kBox, TextBox bBox, byte[] frame, int epoch)
        {
            if (session == null || session.Epoch != epoch) return;
            if (session.Receive(frame) && session.Actual is { } values)
            {
                // G9保证float32回读后再写不会因显示精度降低而改变系数。
                // 1.5mΩ 模式下下位机的 b 是线上口径，还原为界面实际电流口径后显示；经本机写入的 b 再写回仍是同一个线上值。
                // 0x0302与0x0303共用本函数：两组标定的 k、b 在 1.5mΩ 模式下按同一规则换算。
                var display = InputShuntScale.FromWire(values);
                kBox.Text = display.K.ToString("G9", CultureInfo.InvariantCulture);
                bBox.Text = display.B.ToString("G9", CultureInfo.InvariantCulture);
            }
            RenderCalibrations();
        }
    }
}
