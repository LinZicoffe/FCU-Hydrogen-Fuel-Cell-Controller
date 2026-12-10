using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.Services;
using HC = HandyControl.Controls;

namespace FCU_氢燃料电池控
{
    /// <summary>
    /// 输入采样电阻规格：下拉选择、本机保存，以及切换后对界面电流设定值的防错处理。
    /// 收发两端的换算本身见 <see cref="InputShuntScale"/>。
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// 切换采样电阻规格前的二次确认（标题、正文），返回 true 表示同意。
        /// 离线回归经反射替换以避免阻塞对话框；为空时弹出 MessageBox。
        /// </summary>
        private Func<string, string, bool>? _inputShuntConfirm = null;

        /// <summary>串口设置区说明的常态文案；下拉框选中了尚未应用的规格时换成橙色提醒。</summary>
        private const string InputShuntHintNormal =
            "按电控板规格选择，切换需确认并保存到本机。1.5mΩ 时设定电流下发前 ×0.75，上报的输入电流和功率 ×4/3；切换后请重新读取整套电流参数。";

        private static readonly Brush InputShuntNormalBackground = FrozenBrush(0xF5, 0xF5, 0xF5);
        private static readonly Brush InputShuntNormalBorder = FrozenBrush(0xBD, 0xBD, 0xBD);
        private static readonly Brush InputShuntNormalText = FrozenBrush(0x61, 0x61, 0x61);
        private static readonly Brush InputShuntMutedText = FrozenBrush(0x75, 0x75, 0x75);
        private static readonly Brush InputShuntWarnBackground = FrozenBrush(0xFF, 0xF3, 0xE0);
        private static readonly Brush InputShuntWarnBorder = FrozenBrush(0xFF, 0x98, 0x00);
        private static readonly Brush InputShuntWarnText = FrozenBrush(0xE6, 0x51, 0x00);

        /// <summary>
        /// 设备进行中、暂停或锁定成功，且 0xF2 上报尚未过期时视为仍在拉载，以最近一次上报为准。
        /// </summary>
        private bool LoadInProgress => (_lastLoadState is 0x01 or 0x03 or 0x05) &&
            _lastLoadStatusAt is { } reportedAt && Environment.TickCount64 - reportedAt <= LoadDataStaleAfterMs;

        private static Brush FrozenBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 启动时读入上次保存的采样电阻规格，并显示到串口设置。读失败时退回 2mΩ。
        /// </summary>
        private void LoadInputShuntMode()
        {
            if (!InputShuntSettings.LoadIntoProtocol(out string? error))
            {
                UpdateStatus(error ?? "输入采样电阻配置无效，已改用 2mΩ");
            }

            RenderInputShuntMode();
        }

        /// <summary>
        /// 让下拉框、串口设置区说明、电流设置页提示条、标定说明和监控页口径提示跟随当前采样电阻规格。
        /// </summary>
        private void RenderInputShuntMode()
        {
            var current = ProtocolConstants.InputShunt;
            string currentName = current.ToString();
            cbx_InputShuntMode.SelectedItem = cbx_InputShuntMode.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => item.Tag as string == currentName) ?? cbx_InputShuntMode.Items[0];

            bool is1p5mOhm = current == ProtocolConstants.InputShuntMode.Shunt1p5mOhm;
            tbk_InputShuntModeBanner.Text = is1p5mOhm
                ? "输入采样电阻 1.5mΩ：设定电流下发前 ×0.75，上报的输入电流和功率 ×4/3，界面均按实际电流显示"
                : "输入采样电阻 2mΩ：设定电流和上报值均不换算";
            bd_InputShuntBanner.Background = is1p5mOhm ? InputShuntWarnBackground : InputShuntNormalBackground;
            bd_InputShuntBanner.BorderBrush = is1p5mOhm ? InputShuntWarnBorder : InputShuntNormalBorder;
            tbk_InputShuntModeBanner.Foreground = is1p5mOhm ? InputShuntWarnText : InputShuntNormalText;
            string calibrationRule = is1p5mOhm
                ? "当前采样电阻 1.5mΩ：k、b 仍按实际电流（A）填写，上位机自动把 b ×0.75 后写入下位机，回读时再还原；k 不变。"
                : "当前采样电阻 2mΩ：k、b 原样写入下位机。";
            tbk_CurrentCalibrationShuntHint.Text = calibrationRule +
                "标定是按所选规格拟合的，切换规格后原标定失效，请先恢复 k=1、b=0 再重新标定。";
            // 0x0303 反馈电流标定与 0x0302 走同一条换算（下位机的 b 作用在未换算的线上电流上），两组共用同一段口径说明。
            tbk_FeedbackCalibrationShuntHint.Text = calibrationRule +
                "反馈电流标定同样是按所选规格拟合的，切换规格后原标定失效，请先恢复 k=1、b=0 再重新标定。";
            // 监控页的输入电流同样经过换算：板子与所选规格不符时，这里的读数会与钳表相差 25%～33%。
            tbk_MonitorInputShuntHint.Text = is1p5mOhm
                ? "输入采样电阻 1.5mΩ：DCDC 输入电流已换算为实际值显示（设备上报值 ×4/3）"
                : "输入采样电阻 2mΩ：DCDC 输入电流按设备上报值显示，不换算";
            tbk_MonitorInputShuntHint.Foreground = is1p5mOhm ? InputShuntWarnText : InputShuntMutedText;
            RenderInputShuntPendingHint();
        }

        /// <summary>下拉框当前选中的规格；选中项无效时为 null。</summary>
        private ProtocolConstants.InputShuntMode? SelectedInputShunt()
        {
            if (cbx_InputShuntMode.SelectedItem is not ComboBoxItem item || item.Tag is not string tag ||
                !Enum.TryParse(tag, out ProtocolConstants.InputShuntMode selected) || !Enum.IsDefined(selected))
            {
                return null;
            }

            return selected;
        }

        /// <summary>
        /// 下拉框选中了尚未应用的规格时给出提醒：此时运行值、提示条和收发换算都仍是原规格，
        /// 避免「已选中」被当成「已生效」。
        /// </summary>
        private void RenderInputShuntPendingHint()
        {
            if (SelectedInputShunt() is { } pending && pending != ProtocolConstants.InputShunt)
            {
                tbk_InputShuntHint.Text = $"已选择 {InputShuntScale.NameOf(pending)}，尚未生效：点击「应用」并确认后才切换。";
                tbk_InputShuntHint.Foreground = InputShuntWarnText;
            }
            else
            {
                tbk_InputShuntHint.Text = InputShuntHintNormal;
                tbk_InputShuntHint.Foreground = InputShuntMutedText;
            }
        }

        private void cbx_InputShuntMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // 构造期间 XAML 先设 SelectedIndex 再挂本事件，此时说明控件可能尚未创建。
            if (tbk_InputShuntHint != null) RenderInputShuntPendingHint();
        }

        private void Btn_ApplyInputShuntMode_Click(object sender, RoutedEventArgs e)
        {
            if (_blUpgradeMode || _upgradePrecheckMode || FirmwareUpgradeView.IsBusy)
            {
                // 升级期间普通发送被锁，切换后的自动重读发不出去，界面却会被清空。
                RenderInputShuntMode();
                const string upgrading = "固件升级操作进行中，暂不能切换输入采样电阻";
                UpdateStatus(upgrading);
                HC.Growl.Warning(upgrading);
                return;
            }

            // 只解析、不生效：确认之前当前规格不能变。
            ProtocolConstants.InputShuntMode? selected = SelectedInputShunt();
            if (selected == null)
            {
                RenderInputShuntMode();
                const string invalid = "采样电阻规格无效，请选择 2mΩ 或 1.5mΩ";
                UpdateStatus(invalid);
                HC.Growl.Warning(invalid);
                return;
            }

            if (selected.Value == ProtocolConstants.InputShunt)
            {
                UpdateStatus($"输入采样电阻已是 {InputShuntScale.DisplayName}，未改变");
                return;
            }

            string name = InputShuntScale.NameOf(selected.Value);
            string effect = selected.Value == ProtocolConstants.InputShuntMode.Shunt1p5mOhm
                ? "设定电流下发前乘 0.75，上报的输入电流和输入功率乘 4/3"
                : "设定电流和上报值均不换算";
            string message =
                $"即将把输入采样电阻切换为 {name}：{effect}。\n\n" +
                "请确认电控板输入采样电阻的规格，选错会使实际电流偏差 25%～33%。\n" +
                "切换后会清空界面上的电流设定值（峰值电流、电流步长、时序电流、目标电流）、标定 k、b、监控页的输入偏差等旧口径读数，" +
                (_isSerialOpen ? "并自动重新读取整套电流参数；标定 k、b 需另行读取。" : "连接设备后请先读取整套电流参数。") + "\n" +
                "若设备已做过 0x0302 或 0x0303 标定：系数是按切换前的规格拟合的，切换后请重新标定。" +
                (LoadInProgress ? "\n\n设备处于拉载流程中：切换只改变上位机的显示口径，设备实际拉载不变，监控数值将按新规格重新换算。" : "");
            bool confirmed = _inputShuntConfirm != null
                ? _inputShuntConfirm("切换输入采样电阻", message)
                : MessageBox.Show(this, message, "切换输入采样电阻", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
            if (!confirmed)
            {
                RenderInputShuntMode();
                UpdateStatus($"已取消切换，输入采样电阻仍为 {InputShuntScale.DisplayName}");
                return;
            }

            ProtocolConstants.TrySetInputShunt(selected.Value);
            // 旧口径的界面值随即清空，避免被原样回写。
            ClearLoadCurrentInputsForShuntChange();
            RenderInputShuntMode();

            string status = $"输入采样电阻已切换为 {name}：{effect}";
            try
            {
                InputShuntSettings.SaveCurrent();
                status += "，并已保存到本机";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                status += "，但保存失败，下次启动会恢复上次成功保存的规格";
                HC.Growl.Warning("采样电阻规格本次有效，但保存失败，下次启动会恢复上次成功保存的规格");
            }

            if (!_isSerialOpen)
            {
                status += "；连接设备后请先读取整套电流参数";
            }

            UpdateStatus(status);

            if (_isSerialOpen)
            {
                btn_ReadLoadParams_Click(sender, e);
            }
        }

        /// <summary>
        /// 采样电阻规格切换后，界面上旧的电流值不再代表设备里的同一段电流：设定值清空以免被原样回写，
        /// 读数置空以免继续按旧口径显示。时间、电压、系数等与采样电阻无关的量保持不动。
        /// </summary>
        private void ClearLoadCurrentInputsForShuntChange()
        {
            tbx_LoadPeakCurrent.Text = string.Empty;
            tbx_LoadCurrentStep.Text = string.Empty;
            tbx_TargetCurrent.Text = string.Empty;
            foreach (TextBox box in LoadSequenceCurrentBoxes())
            {
                box.Text = string.Empty;
            }
            // 配方编辑区（当前隐藏）同样可能装有设备回读的旧口径值，按未用行约定清零。
            ClearRecipeTextBoxes();

            // 两组标定框里可能是切换前读回的旧口径 b，留着会被按新口径再换算一次后写回设备。
            // 先复位会话：在途事务的结果属于旧口径，已排队但尚未派发的回读不得再回填已清空的输入框。
            tbx_CurrentCalibrationK.Text = string.Empty;
            tbx_CurrentCalibrationB.Text = string.Empty;
            _currentCalibration?.Reset();
            _currentCalibration?.ReportRejection("采样电阻规格已切换，k、b 已清空；请重新读取标定参数后再写入");
            tbx_FeedbackCalibrationK.Text = string.Empty;
            tbx_FeedbackCalibrationB.Text = string.Empty;
            _feedbackCalibration?.Reset();
            _feedbackCalibration?.ReportRejection("采样电阻规格已切换，k、b 已清空；请重新读取标定参数后再写入");
            RenderCalibrations();

            // 监控页手填的输入偏差是按旧口径的显示值录入的；设备空闲时 0xF2 不周期上报，
            // 拉载状态面板的电流、功率会一直留在旧口径，所以一并置空。
            tbx_DCDCInputCurrentOffset.Text = "0";
            tbk_LoadCurrentCurrent.Text = tbk_LoadTargetCurrent.Text = tbk_LoadCurrentPower.Text = "--";
            tbk_LoadMaxPower.Text = tbk_LoadLockCurrent.Text = "--";

            if (_viewModel != null) _viewModel.DCDCInputCurrent = "--";
            _currentInputVoltage = _currentInputCurrent = 0;
            // 电堆信息缓存已清，功率曲线暂停出点，直到下一次 0x87 上报；否则这段时间会画出零功率。
            _lastStackInfoAt = null;
            RenderMonitoringStatus();
            _inputPowerValues.Clear();
            _timeValues.Clear();
        }

        private TextBox[] LoadSequenceCurrentBoxes() => new TextBox[]
        {
            tbx_Seq1_Current, tbx_Seq2_Current, tbx_Seq3_Current, tbx_Seq4_Current, tbx_Seq5_Current,
            tbx_Seq6_Current, tbx_Seq7_Current, tbx_Seq8_Current, tbx_Seq9_Current, tbx_Seq10_Current,
            tbx_Seq11_Current, tbx_Seq12_Current, tbx_Seq13_Current, tbx_Seq14_Current, tbx_Seq15_Current
        };
    }
}
