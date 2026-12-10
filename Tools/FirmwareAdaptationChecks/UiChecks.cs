using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FCU_氢燃料电池控;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.Managers;
using FCU_氢燃料电池控.Models;
using FCU_氢燃料电池控.Services;
using FCU_氢燃料电池控.ViewModels;

internal static class UiChecks
{
    private sealed class FakeSerial : SerialPortManager
    {
        public readonly List<byte[]> Sent = new();
        public Action<byte[]>? OnSend;
        public bool FailSend;
        public override bool SendData(byte[] frame)
        {
            if (SendBlocked?.Invoke(frame) == true) return false;
            if (FailSend) return false;
            Sent.Add(frame);
            OnSend?.Invoke(frame);
            return true;
        }
    }

    private static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Get(object o, string name) => typeof(MainWindow).GetField(name, Flags)!.GetValue(o);
    private static void Set(object o, string name, object? value) => typeof(MainWindow).GetField(name, Flags)!.SetValue(o, value);
    private static object? Call(object o, string name, params object[] args) => typeof(MainWindow).GetMethod(name, Flags)!.Invoke(o, args);

    public static void Run(string? renderDirectory = null)
    {
        string savedResponseWindowPath = ResponseWindowSettings.StoragePath;
        string responseWindowDir = Path.Combine(Path.GetTempPath(), "fcu-rw-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(responseWindowDir);
        ResponseWindowSettings.StoragePath = Path.Combine(responseWindowDir, "shared-response-window.json");
        string savedInputShuntPath = InputShuntSettings.StoragePath;
        InputShuntSettings.StoragePath = Path.Combine(responseWindowDir, "input-shunt-mode.json");
        var app = new App(); app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow("离线回归");
        var vm = (MainViewModel)window.DataContext;
        var serial = new FakeSerial();
        typeof(MainViewModel).GetField("_serialPortManager", Flags)!.SetValue(vm, serial);
        serial.ConnectionStateChanged += (_, connected) => Call(window, "OnSerialConnectionChanged", serial, connected);
        void Port(string port) => typeof(SerialPortManager).GetField("_serialPort", Flags)!.SetValue(serial, new SerialPort(port));
        var mode = (CheckBox)window.FindName("chk_DirectBmsMode");
        try
        {
            CheckResponseWindowOption(window);
            CheckInputShuntOption(window, vm);
            Program.Check(mode.IsChecked != true && serial.Sent.Count == 0, "default cache UI sends no takeover");
            mode.IsChecked = true; // 离线选择，不触发实际串口。
            Port("COM1"); Set(window, "_isSerialOpen", true);
            Program.Check((bool)Call(window, "SendBmsPollEnable", (byte)0)!, "lease acquired on COM1");
            Port("COM2");
            Program.Check(!(bool)Call(window, "SendBmsPollEnable", (byte)0)! && (string?)Get(window, "_bmsBusOwnerPort") == "COM1",
                "unreturned owner cannot be overwritten by another port");
            Port("COM1");
            serial.OnSend = f =>
            {
                if (f[3] == 0x0D && f[5] == 1)
                {
                    Set(window, "_bmsPollAckReceived", true); Set(window, "_bmsPollAckSuccess", true);
                }
            };
            // 地址非法时归还仍应使用先前owner地址1；故意直接改字段，避免先触发地址变更归还。
            var savedAddress = (string)typeof(MainViewModel).GetProperty("DeviceAddress")!.GetValue(vm)!;
            var addressField = typeof(MainViewModel).GetFields(Flags).First(f => f.Name == "_deviceAddress");
            addressField.SetValue(vm, "invalid");
            Call(window, "OnBeforeSerialClose");
            Program.Check(serial.Sent[^1][2] == 1 && serial.Sent[^1][5] == 1 && !(bool)Get(window, "_bmsBusMayBeOwned")!,
                "invalid address textbox still returns saved owner");
            addressField.SetValue(vm, savedAddress);
            // 接管等待DoEvents期间切换模式，嵌套归还的ACK不能被外层当作接管成功。
            serial.OnSend = f =>
            {
                if (f[3] != 0x0D) return;
                if (f[5] == 0) Dispatcher.CurrentDispatcher.BeginInvoke(() => mode.IsChecked = false);
                else { Set(window, "_bmsPollAckReceived", true); Set(window, "_bmsPollAckSuccess", true); }
            };
            Call(window, "TakeOverBmsBusWithConfirm");
            Program.Check(mode.IsChecked == false && !(bool)Get(window, "_bmsTakeoverConfirmed")! &&
                serial.Sent[^1][5] == 1 && !(bool)Get(window, "_bmsBusMayBeOwned")!, "mode switch cancels pumped takeover permanently");
            Set(window, "_isSerialOpen", false); mode.IsChecked = true; Set(window, "_isSerialOpen", true);
            serial.Sent.Clear();
            serial.OnSend = f =>
            {
                if (f[3] != 0x0D) return;
                if (f[5] == 0) Dispatcher.CurrentDispatcher.BeginInvoke(() => vm.DeviceAddress = "2");
                else { Set(window, "_bmsPollAckReceived", true); Set(window, "_bmsPollAckSuccess", true); }
            };
            Call(window, "TakeOverBmsBusWithConfirm");
            Program.Check(mode.IsChecked == false && !(bool)Get(window, "_bmsTakeoverConfirmed")! &&
                serial.Sent.All(f => f[2] == 1) && serial.Sent[^1][5] == 1,
                "address change during pump returns original target without new takeover");
            Set(window, "_isSerialOpen", false); mode.IsChecked = true; Set(window, "_isSerialOpen", true);
            serial.OnSend = f =>
            {
                if (f[3] != 0x0D) return;
                if (f[5] == 0) Dispatcher.CurrentDispatcher.BeginInvoke(() =>
                {
                    Call(window, "CancelBmsTakeover"); // 手动归还按钮在确认弹窗前调用的同一入口
                    Call(window, "OnBeforeSerialClose");
                });
                else { Set(window, "_bmsPollAckReceived", true); Set(window, "_bmsPollAckSuccess", true); }
            };
            Call(window, "TakeOverBmsBusWithConfirm");
            Program.Check(!(bool)Get(window, "_bmsTakeoverConfirmed")! && serial.Sent[^1][5] == 1,
                "manual return cancels outer takeover even though checkbox remains selected");
            mode.IsChecked = false;
            // 默认缓存连接/断开不会写0D。
            serial.Sent.Clear(); serial.OnSend = null;
            Call(window, "OnSerialConnectionChanged", serial, true);
            Call(window, "OnBeforeSerialClose");
            Program.Check(serial.Sent.All(f => f[3] != 0x0D), "cache connection and normal close do not write Flash");
            var standby = (StandbyPeriodSession)Get(window, "_standbyPeriod")!;
            var calibration = (CurrentCalibrationSession)Get(window, "_currentCalibration")!;
            var feedback = (CurrentCalibrationSession)Get(window, "_feedbackCalibration")!;
            var parameterWrite = (ParameterWriteSession)Get(window, "_parameterWrite")!;
            serial.SendBlocked = f => standby.Blocks(f) || calibration.Blocks(f) || feedback.Blocks(f) || parameterWrite.Blocks(f) ||
                ((OrdinaryQueryTracker)Get(window, "_ordinaryQueries")!).Blocks(f);
            var input = (TextBox)window.FindName("tbx_StandbyPeriod");
            var write = (Button)window.FindName("btn_WriteStandbyPeriod");
            foreach (string invalid in new[] { "0", "65536", "1.5", "-1", "abc" })
            {
                input.Text = invalid; int count = serial.Sent.Count;
                write.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.Check(serial.Sent.Count == count && !standby.IsBusy, "invalid period UI sends nothing");
                Call(window, "RenderStandbyPeriod");
                Program.Check(((TextBlock)window.FindName("tbk_StandbyPeriodStatus")).Text.Contains("整数"),
                    "period validation survives periodic rendering");
            }
            input.Text = "10"; write.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(standby.IsBusy && serial.Sent[^1][3] == 0x0B, "standby button sends write");
            Program.Check(!(bool)Call(window, "SetParameter", "test", (byte)3, (Func<byte[]>)(() => new byte[12]))!,
                "shared SetParameter reports false when lease blocks it");
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x82, new byte[] { 0 }));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Program.Check(standby.IsBusy && !standby.Verified && serial.Sent[^1][3] == 0x0A, "actual82 route asks readback before success");
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x8A, new byte[] { 9, 2, 0, 0, 10 }));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Program.Check(standby.Verified && input.Text == "10" && ((TextBlock)window.FindName("tbk_StandbyPeriodStatus")).Text.Contains("一致"),
                "actual8A route fills period and verifies");
            Call(window, "OnFrameSent", ProtocolHandler.BuildRequestFrame(2, 3, new byte[12]));
            int sentBeforeQuiet = serial.Sent.Count;
            Call(window, "BeginStandbyPeriod", false);
            Program.Check(!standby.IsBusy && serial.Sent.Count == sentBeforeQuiet && standby.Status.Contains("等待响应"),
                "real OnFrameSent shared82 quiet window gates standby start");
            Set(window, "_lastSharedSetAt", Environment.TickCount64 - 3000);
            Call(window, "BeginStandbyPeriod", true);
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x82, new byte[] { 0 }));
            standby.Reset(); standby.Read(2);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Program.Check(standby.IsBusy && !standby.Verified && !standby.Status.Contains("保存成功"),
                "queued ACK before reset cannot advance a new epoch");
            var view = window.FindName("FirmwareUpgradeView");
            var bridge = (FCU_氢燃料电池控.Views.FirmwareUpgradeView.IBlHostBridge)
                view.GetType().GetField("_bridge", Flags)!.GetValue(view)!;
            Program.Check(!bridge.TryPrepareUpgrade(), "upgrade rejected while standby transaction pending");
            standby.Reset(); Set(window, "_lastSharedSetAt", -3001L);
            Set(window, "_pendingSocReadDeviceAddress", (byte?)2);
            Program.Check(!bridge.TryPrepareUpgrade(), "upgrade rejected while standalone SOC read pending");
            Set(window, "_pendingSocReadDeviceAddress", null);
            Program.Check(!bridge.TryPrepareUpgrade() && standby.MayHaveLateAck,
                "upgrade also waits for cancelled standby write late ACK window");
            typeof(StandbyPeriodSession).GetField("_quietUntil", Flags)!.SetValue(standby, Environment.TickCount64 - 1);
            Program.Check(bridge.TryPrepareUpgrade() && (bool)Get(window, "_upgradePrecheckMode")!, "upgrade preparation locks ordinary sends");
            Program.Check(!(bool)Call(window, "SendFrame", FirmwareMainProtocol.ReadBmsCache(2))!, "cache cannot send during upgrade prechecks");
            view.GetType().GetField("_busy", Flags)!.SetValue(view, true);
            bridge.SetBlMode(true); bridge.SetBlMode(false); // 模拟S8恢复AA55分流，但探活尚未结束
            Program.Check((bool)Get(window, "_upgradePrecheckMode")! && !(bool)Get(window, "_blUpgradeMode")! &&
                !(bool)Call(window, "SendFrame", FirmwareMainProtocol.ReadBmsCache(2))!, "S8 still blocks ordinary requests while AA55 probe runs");
            Program.Check(!((FrameworkElement)window.FindName("pnl_SerialActions")).IsEnabled, "upgrade locks target address and serial actions until completion");
            view.GetType().GetField("_busy", Flags)!.SetValue(view, false);
            bridge.SetBlMode(false);
            Program.Check(!(bool)Get(window, "_upgradePrecheckMode")!, "precheck exit always unlocks");
            Program.Check(!(bool)Get(window, "_suppressNextAutoBmsPoll")!, "final upgrade exit clears reconnect suppression");
            Call(window, "OnSerialConnectionChanged", serial, false);
            mode.IsChecked = true;
            serial.OnSend = f =>
            {
                if (f[3] == 0x0D) { Set(window, "_bmsPollAckReceived", true); Set(window, "_bmsPollAckSuccess", true); }
            };
            Call(window, "OnSerialConnectionChanged", serial, true);
            Program.Check((bool)Get(window, "_bmsTakeoverConfirmed")! && serial.Sent[^1][3] == 0x0D && serial.Sent[^1][5] == 0,
                "ordinary reconnect after upgrade still takes over explicit direct diagnostic mode");
            Call(window, "UpdateLoadBlockBanner", new FCU_氢燃料电池控.Models.BmsData { Online = true, Soc = 99 });
            Program.Check(((TextBlock)window.FindName("tbk_LoadBlockReason")).Text.Contains("门控与BMS故障耦合不可用"),
                "direct diagnostic data must not claim FCU gates remain active");
            Call(window, "OnBeforeSerialClose");
            Call(window, "OnSerialConnectionChanged", serial, false);
            // 覆盖真实NormalizeExit→VM.Close→BeforeSerialClose→归还→关闭闭环。
            foreach (string exitPath in new[] { "success", "cancel", "precheck-failure" })
            {
                Port("COM1"); Set(window, "_isSerialOpen", true);
                serial.OnSend = f =>
                {
                    if (f[3] == 0x0D)
                        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(f[2], 0x8D, new byte[] { 0 }));
                };
                Call(window, "SendBmsPollEnable", (byte)0);
                Set(window, "_lastSharedSetAt", -3001L);
                Program.Check(bridge.TryPrepareUpgrade(), $"{exitPath}: prepare with saved BMS owner");
                view.GetType().GetField("_busy", Flags)!.SetValue(view, true);
                if (exitPath != "precheck-failure") bridge.SetBlMode(true);
                bridge.SetBlMode(false);
                Program.Check(!(bool)Call(window, "SendFrame", FirmwareMainProtocol.ReadBmsCache(2))!, $"{exitPath}: ordinary lock remains");
                int beforeReturn = serial.Sent.Count;
                Program.Check(bridge.NormalizeExit(true), $"{exitPath}: real NormalizeExit confirms return");
                Program.Check(serial.Sent.Skip(beforeReturn).Any(f => f[2] == 2 && f[3] == 0x0D && f[5] == 1) &&
                    !(bool)Get(window, "_bmsBusMayBeOwned")! && serial.PortName == null && !(bool)Get(window, "_isSerialOpen")!,
                    $"{exitPath}: owner returned with ACK before close");
                view.GetType().GetField("_busy", Flags)!.SetValue(view, false); bridge.SetBlMode(false);
            }
            // 未获归还ACK必须保留未归还owner，并返回失败，不能声称已恢复。
            Port("COM1"); Set(window, "_isSerialOpen", true); serial.OnSend = null;
            Call(window, "SendBmsPollEnable", (byte)0);
            Set(window, "_lastSharedSetAt", -3001L); bridge.TryPrepareUpgrade();
            view.GetType().GetField("_busy", Flags)!.SetValue(view, true); bridge.SetBlMode(false);
            Program.Check(!bridge.NormalizeExit(true) && (bool)Get(window, "_bmsBusMayBeOwned")! && serial.PortName == null,
                "unconfirmed return is not reported as restored");
            view.GetType().GetField("_busy", Flags)!.SetValue(view, false); bridge.SetBlMode(false);
            Set(window, "_bmsBusMayBeOwned", false); // 清理本假传输未确认场景，避免影响可选呈现
            mode.IsChecked = false;
            var cache = (BmsCacheSession)Get(window, "_bmsCache")!;
            cache.Reset(); cache.Request(2);
            int oldCacheEpoch = cache.Epoch;
            byte[] cachedFrame = ProtocolHandler.BuildRequestFrame(2, 0x91,
                Convert.FromHexString("033CFB2E1194000000000000030000000000"));
            Call(window, "OnFrameReceived", cachedFrame); // 已到RX但尚未派发到UI
            cache.Reset(); cache.Request(2); // 同地址重连后新的请求
            Program.Check(cache.Epoch != oldCacheEpoch, "cache reset/request advances epoch");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(cache.Snapshot == null && cache.Waiting, "queued cache from previous session cannot satisfy new same-address request");
            Call(window, "OnFrameReceived", cachedFrame);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(cache.Snapshot?.Soc == 60 && !cache.Waiting, "current session queued cache is accepted");
            cache.Reset(); Set(window, "_isSerialOpen", true); Port("COM1"); serial.OnSend = null;
            CheckCalibrationCurrent(window, vm);
            var kInput = (TextBox)window.FindName("tbx_CurrentCalibrationK");
            var bInput = (TextBox)window.FindName("tbx_CurrentCalibrationB");
            var calRead = (Button)window.FindName("btn_ReadCurrentCalibration");
            var calWrite = (Button)window.FindName("btn_WriteCurrentCalibration");
            var calStatus = (TextBlock)window.FindName("tbk_CurrentCalibrationStatus");
            Program.Check(kInput.Text == "1" && bInput.Text == "0", "0302 UI defaults are neutral coefficients");
            foreach (var invalid in new[] { ("0", "0"), ("-1", "0"), ("NaN", "0"), ("Infinity", "0"),
                ("1e100", "0"), ("1", "NaN"), ("1", "-Infinity"), ("1", "abc"), ("1", "1,5") })
            {
                kInput.Text = invalid.Item1; bInput.Text = invalid.Item2; Set(window, "_lastSharedSetAt", -3001L);
                int before = serial.Sent.Count; calWrite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Call(window, "RenderCurrentCalibration");
                Program.Check(!calibration.IsBusy && serial.Sent.Count == before && calStatus.Text.Contains("有限"), "0302 UI invalid input persists and sends nothing");
            }
            kInput.Text = "0.945833"; bInput.Text = "-0.788056";
            Call(window, "OnFrameSent", ProtocolHandler.BuildRequestFrame(2, 5, new byte[6]));
            int beforeCal = serial.Sent.Count; calRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(!calibration.IsBusy && serial.Sent.Count == beforeCal && calStatus.Text.Contains("等待响应"), "0302 quiet window gates real UI");
            Set(window, "_lastSharedSetAt", -3001L);
            calWrite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var expectedCal = new FCU_氢燃料电池控.Models.CurrentCalibration(.945833f, -.788056f);
            Program.Check(calibration.IsBusy && serial.Sent[^1].SequenceEqual(CurrentCalibrationProtocol.Write(2, expectedCal)) &&
                !kInput.IsEnabled && !calWrite.IsEnabled, "0302 actual UI sends only BE k/b and freezes editing");
            Program.Check(!(bool)Call(window, "SendFrame", FirmwareMainProtocol.ReadBmsCache(2))! &&
                !(bool)Call(window, "SetParameter", "DCDC", (byte)5, (Func<byte[]>)(() => Convert.FromHexString("030100500014")))!, "0302 lease blocks ordinary legacy sends");
            Call(window, "BeginStandbyPeriod", false);
            Program.Check(!standby.IsBusy && !bridge.TryPrepareUpgrade(), "0302 blocks standby and upgrade during transaction");
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x82, new byte[] { 0 }));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(calibration.IsBusy && !calibration.Verified && serial.Sent[^1].SequenceEqual(CurrentCalibrationProtocol.Read(2)), "0302 actual ACK starts readback before success");
            byte[] calBack = ProtocolHandler.BuildRequestFrame(2, 0x8A, new byte[] { 3, 2, 0 }
                .Concat(CurrentCalibrationProtocol.Write(2, expectedCal)[7..15]).ToArray());
            Call(window, "OnFrameReceived", calBack);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(calibration.Verified && kInput.IsEnabled && calStatus.Text.Contains("回读一致") &&
                float.Parse(kInput.Text, System.Globalization.CultureInfo.InvariantCulture) == expectedCal.K &&
                float.Parse(bInput.Text, System.Globalization.CultureInfo.InvariantCulture) == expectedCal.B, "0302 actual readback roundtrips float32 through UI");
            Set(window, "_lastSharedSetAt", -3001L); calRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string savedK = kInput.Text, savedB = bInput.Text;
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x8A, new byte[] { 3, 2, 0 }));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(calStatus.Text.Contains("不支持") && kInput.Text == savedK && bInput.Text == savedB, "0302 old firmware cannot zero inputs or claim success");
            calRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Call(window, "OnFrameReceived", calBack); calibration.Reset(); calibration.Read(2);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(calibration.IsBusy && calibration.Actual == null, "0302 queued old readback rejected after new same-address epoch");
            Call(window, "OnSerialConnectionChanged", serial, false);
            Program.Check(!calibration.IsBusy && calibration.Actual == null && calStatus.Text.Contains("中断"), "0302 disconnect clears pending session and reports uncertainty");
            Set(window, "_isSerialOpen", true); Set(window, "_lastSharedSetAt", -3001L); calibration.Read(2);
            vm.DeviceAddress = "3";
            Program.Check(!calibration.IsBusy && calibration.Actual == null, "0302 target change resets session");
            vm.DeviceAddress = "2"; calibration.Read(2);
            Call(window, "ResetFirmwareMainSession");
            Program.Check(!calibration.IsBusy && kInput.IsEnabled, "0302 common mode/upgrade reset releases UI");
            // 默认显示回归，呈现时不把示例系数当已保存默认值。
            kInput.Text = "1"; bInput.Text = "0";
            // 0x0303输入反馈电流标定：与0x0302共用门禁、租约和RX分流，两组互斥且回读不串输入框。
            // 上一段的写入与断线可能留下迟到应答窗口：先按真实时钟等其过期，后面的门禁用例才只受被测条件影响。
            for (int i = 0; i < 100 && (((ParameterWriteSession)Get(window, "_parameterWrite")!).MayHaveLateAck ||
                ((StandbyPeriodSession)Get(window, "_standbyPeriod")!).MayHaveLateAck || calibration.MayHaveLateAck); i++)
            { System.Threading.Thread.Sleep(20); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); }
            // 门禁用例的前提：除被测条件外其余共享门禁空闲，避免用例因别的门禁“顺带”拦截而误通过。
            void AssertGatesIdle(string where)
            {
                var writeSession = (ParameterWriteSession)Get(window, "_parameterWrite")!;
                var standbySession = (StandbyPeriodSession)Get(window, "_standbyPeriod")!;
                var queries = (OrdinaryQueryTracker)Get(window, "_ordinaryQueries")!;
                Program.Check(!writeSession.IsBusy && !writeSession.MayHaveLateAck && !standbySession.IsBusy && !standbySession.MayHaveLateAck &&
                    !queries.IsBusy && !queries.MayHaveLateReply && !(bool)Get(window, "_awaitingStackInfo")! &&
                    !(bool)Get(window, "_bmsBusExchangeInProgress")! && !(bool)Get(window, "_bmsReturnInFlight")!, where + ": other shared gates are idle");
            }
            var fitK = (TextBox)window.FindName("tbx_FeedbackCalibrationK");
            var fitB = (TextBox)window.FindName("tbx_FeedbackCalibrationB");
            var fitRead = (Button)window.FindName("btn_ReadFeedbackCalibration");
            var fitWrite = (Button)window.FindName("btn_WriteFeedbackCalibration");
            var fitStatus = (TextBlock)window.FindName("tbk_FeedbackCalibrationStatus");
            Program.Check(fitK.Text == "1" && fitB.Text == "0" && fitStatus.Text.Contains("输入反馈电流标定"), "0303 UI defaults are neutral coefficients");
            foreach (var invalid in new[] { ("0", "0"), ("-1", "0"), ("NaN", "0"), ("Infinity", "0"),
                ("1e100", "0"), ("1", "NaN"), ("1", "-Infinity"), ("1", "abc"), ("1", "1,5") })
            {
                fitK.Text = invalid.Item1; fitB.Text = invalid.Item2; Set(window, "_lastSharedSetAt", -3001L);
                int before = serial.Sent.Count; fitWrite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Call(window, "RenderFeedbackCalibration");
                Program.Check(!feedback.IsBusy && serial.Sent.Count == before && fitStatus.Text.Contains("有限"), "0303 UI invalid input persists and sends nothing");
            }
            fitK.Text = "0.9712"; fitB.Text = "-0.2675";
            AssertGatesIdle("0303 quiet window");
            Call(window, "OnFrameSent", ProtocolHandler.BuildRequestFrame(2, 5, new byte[6]));
            int beforeFit = serial.Sent.Count; fitRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(!feedback.IsBusy && serial.Sent.Count == beforeFit && fitStatus.Text.Contains("等待响应"), "0303 quiet window gates real UI");
            Set(window, "_lastSharedSetAt", -3001L);
            fitWrite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var expectedFit = new FCU_氢燃料电池控.Models.CurrentCalibration(.9712f, -.2675f);
            Program.Check(feedback.IsBusy && serial.Sent[^1].SequenceEqual(CurrentCalibrationProtocol.Write(2, expectedFit, CurrentCalibrationDefinition.Feedback)) &&
                serial.Sent[^1][3] == 5 && serial.Sent[^1][4] == 10 && serial.Sent[^1][5] == 3 && serial.Sent[^1][6] == 3 &&
                serial.Sent[^1][7..15].SequenceEqual(Convert.FromHexString("3F78A090BE88F5C3")) &&
                !fitK.IsEnabled && !fitWrite.IsEnabled, "0303 actual UI sends only 0x0303 BE k/b and freezes editing");
            // 两组标定互斥：0x0303事务期间点0x0302读写，须指明另一组占用；0x0302会话不启动，也不发任何帧。
            AssertGatesIdle("0303 excludes 0302");
            int beforeOther = serial.Sent.Count;
            calRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(!calibration.IsBusy && serial.Sent.Count == beforeOther && calStatus.Text.Contains("另一组标定") &&
                fitStatus.Text.Contains("等待FCU保存"), "0303 transaction rejects 0302 read and names the busy group");
            calWrite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(!calibration.IsBusy && !calibration.Verified && serial.Sent.Count == beforeOther && calStatus.Text.Contains("另一组标定"),
                "0303 transaction rejects 0302 write");
            Call(window, "BeginStandbyPeriod", false);
            // 下列操作都须被门禁直接拒绝（提示“其他指令正在等待响应/状态不变”），而不是放进会话后才被传输层租约拦成“发送失败”。
            Program.Check(!standby.IsBusy && ((TextBlock)window.FindName("tbk_StandbyPeriodStatus")).Text.Contains("其他指令正在等待响应") &&
                !bridge.TryPrepareUpgrade() && feedback.IsBusy, "0303 blocks standby and upgrade by gating during transaction");
            string cacheStatus = cache.Status;
            Call(window, "RequestBmsCache");
            Program.Check(!cache.Waiting && cache.Status == cacheStatus, "0303 transaction does not start BMS cache query");
            Program.Check(!(bool)Call(window, "SendFrame", FirmwareMainProtocol.ReadBmsCache(2))!, "0303 lease blocks raw ordinary sends");
            Program.Check(!(bool)Call(window, "SetParameter", "DCDC", (byte)5, (Func<byte[]>)(() => Convert.FromHexString("030100500014")))! &&
                ((TextBlock)window.FindName("tbk_ParameterWriteStatus")).Text.Contains("其他控制指令正在等待响应"), "0303 blocks ordinary parameter write by gating");
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x82, new byte[] { 0 }));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(feedback.IsBusy && !feedback.Verified && calibration.Actual == null &&
                serial.Sent[^1].SequenceEqual(CurrentCalibrationProtocol.Read(2, CurrentCalibrationDefinition.Feedback)), "0303 actual ACK starts readback before success");
            Call(window, "OnFrameReceived", calBack); // 0x0302回读：RX按ID分流，不推进0x0303也不改其输入框。
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(feedback.IsBusy && !feedback.Verified && fitK.Text == "0.9712" && fitB.Text == "-0.2675", "0302 readback never fills or verifies 0303 inputs");
            byte[] fitBack = ProtocolHandler.BuildRequestFrame(2, 0x8A, new byte[] { 3, 3, 0 }
                .Concat(CurrentCalibrationProtocol.Write(2, expectedFit, CurrentCalibrationDefinition.Feedback)[7..15]).ToArray());
            Call(window, "OnFrameReceived", fitBack);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(feedback.Verified && fitK.IsEnabled && fitStatus.Text.Contains("回读一致") && fitStatus.Text.Contains("输入反馈电流标定") &&
                float.Parse(fitK.Text, System.Globalization.CultureInfo.InvariantCulture) == expectedFit.K &&
                float.Parse(fitB.Text, System.Globalization.CultureInfo.InvariantCulture) == expectedFit.B &&
                kInput.Text == "1" && bInput.Text == "0" && !calibration.Verified, "0303 actual readback roundtrips float32 through UI without touching 0302");
            Set(window, "_lastSharedSetAt", -3001L); fitRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string savedFitK = fitK.Text, savedFitB = fitB.Text;
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x8A, new byte[] { 3, 3, 0 }));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(fitStatus.Text.Contains("不支持") && fitK.Text == savedFitK && fitB.Text == savedFitB, "0303 old firmware cannot zero inputs or claim success");
            fitRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Call(window, "OnFrameReceived", fitBack); feedback.Reset(); feedback.Read(2);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(feedback.IsBusy && feedback.Actual == null, "0303 queued old readback rejected after new same-address epoch");
            Call(window, "OnSerialConnectionChanged", serial, false);
            Program.Check(!feedback.IsBusy && feedback.Actual == null && fitStatus.Text.Contains("中断"), "0303 disconnect clears pending session and reports uncertainty");
            Set(window, "_isSerialOpen", true); Set(window, "_lastSharedSetAt", -3001L); feedback.Read(2);
            vm.DeviceAddress = "3";
            Program.Check(!feedback.IsBusy && feedback.Actual == null, "0303 target change resets session");
            vm.DeviceAddress = "2"; feedback.Reset(); calibration.Reset();
            // 反向互斥：0x0302事务期间点0x0303读写同样被拒绝并指明占用组；0x0303回读也不能满足0x0302会话。
            AssertGatesIdle("0302 excludes 0303");
            calibration.Read(2); beforeFit = serial.Sent.Count;
            fitRead.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(!feedback.IsBusy && serial.Sent.Count == beforeFit && fitStatus.Text.Contains("另一组标定"), "0302 transaction rejects 0303 read and names the busy group");
            fitWrite.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(!feedback.IsBusy && !feedback.Verified && serial.Sent.Count == beforeFit && fitStatus.Text.Contains("另一组标定"), "0302 transaction rejects 0303 write");
            Call(window, "OnFrameReceived", fitBack);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(calibration.IsBusy && calibration.Actual == null && fitK.Text == savedFitK, "0303 readback cannot satisfy 0302 session");
            Call(window, "ResetFirmwareMainSession");
            Program.Check(!feedback.IsBusy && !calibration.IsBusy && fitK.IsEnabled && fitStatus.Text.Contains("尚未读取当前设备输入反馈电流标定"),
                "0303 common mode/upgrade reset releases UI");
            // 默认显示回归，呈现时不把示例系数当已保存默认值。
            fitK.Text = "1"; fitB.Text = "0";
            CheckParameterWrites(window, vm, serial);
            CheckPressureFields(window, vm, serial);
            CheckPollingTimeoutHealth(window, vm, serial);
            CheckProbeRecovery(window, vm, serial);
            CheckMonitoring(window, vm);
            ControlSafetyChecks.Run();
            CheckInputShuntCurrents(window, vm, serial);
            if (renderDirectory != null) RenderPages(window, renderDirectory);
        }
        finally
        {
            Set(window, "_isSerialOpen", false);
            window.Close();
            app.Shutdown();
            ResponseWindowSettings.StoragePath = savedResponseWindowPath;
            InputShuntSettings.StoragePath = savedInputShuntPath;
            ProtocolConstants.TrySetInputShunt(ProtocolConstants.InputShuntMode.Shunt2mOhm);
            ProtocolConstants.TrySetSharedResponseWindowMs(ProtocolConstants.SharedResponseWindowDefaultMs);
            try { Directory.Delete(responseWindowDir, true); } catch (IOException) { }
        }
    }

    private static void CheckResponseWindowOption(MainWindow window)
    {
        var box = (TextBox)window.FindName("txt_ResponseWindowMs");
        Program.Check(box.Text == "200" && ProtocolConstants.SharedResponseWindowMs == 200, "response window UI starts at 200");
        long lastSharedSetAt = (long)Get(window, "_lastSharedSetAt")!;
        Program.Check(lastSharedSetAt == -ProtocolConstants.SharedResponseWindowMaxMs - 1,
            "startup shared-set gate is initialized with the maximum window");
        box.Text = "49";
        Call(window, "Btn_ApplyResponseWindow_Click", box, new RoutedEventArgs());
        Program.Check(ProtocolConstants.SharedResponseWindowMs == 200 && box.Text == "200", "response window UI rejects 49");
        box.Text = "800";
        Call(window, "Btn_ApplyResponseWindow_Click", box, new RoutedEventArgs());
        Program.Check(ProtocolConstants.SharedResponseWindowMs == 800 && box.Text == "800" &&
            File.ReadAllText(ResponseWindowSettings.StoragePath).Contains("800"), "response window UI applies and saves 800");
        var fanTimer = (DispatcherTimer)Get(window, "_fanManualResponseTimeoutTimer")!;
        Call(window, "StartFanManualResponseTimeout");
        Program.Check(fanTimer.Interval == TimeSpan.FromMilliseconds(800), "fan confirm timer takes the applied window");
        Call(window, "StopFanManualResponseTimeout");
        box.Text = "200";
        Call(window, "Btn_ApplyResponseWindow_Click", box, new RoutedEventArgs());
        Program.Check(ProtocolConstants.SharedResponseWindowMs == 200, "response window UI restores 200");
    }

    /// <summary>未连接串口时的采样电阻规格切换：未应用提醒、确认文案、保存、清空、取消与升级拦截。</summary>
    private static void CheckInputShuntOption(MainWindow window, MainViewModel vm)
    {
        Program.Check(!(bool)Get(window, "_isSerialOpen")!, "input shunt option checks start disconnected");
        var combo = (ComboBox)window.FindName("cbx_InputShuntMode");
        var apply = (Button)window.FindName("btn_ApplyInputShuntMode");
        var banner = (TextBlock)window.FindName("tbk_InputShuntModeBanner");
        var bannerBorder = (Border)window.FindName("bd_InputShuntBanner");
        var hint = (TextBlock)window.FindName("tbk_CurrentCalibrationShuntHint");
        var sideHint = (TextBlock)window.FindName("tbk_InputShuntHint");
        var monitorHint = (TextBlock)window.FindName("tbk_MonitorInputShuntHint");
        var peak = (TextBox)window.FindName("tbx_LoadPeakCurrent");
        var step = (TextBox)window.FindName("tbx_LoadCurrentStep");
        var target = (TextBox)window.FindName("tbx_TargetCurrent");
        var seqCurrent = (TextBox)window.FindName("tbx_Seq1_Current");
        var seqTime = (TextBox)window.FindName("tbx_Seq1_Time");
        var kInput = (TextBox)window.FindName("tbx_CurrentCalibrationK");
        var bInput = (TextBox)window.FindName("tbx_CurrentCalibrationB");
        var calStatus = (TextBlock)window.FindName("tbk_CurrentCalibrationStatus");
        // 0x0303 反馈电流标定与 0x0302 共用采样电阻换算和切换清空，口径说明、输入框各自独立。
        var fitHint = (TextBlock)window.FindName("tbk_FeedbackCalibrationShuntHint");
        var fitK = (TextBox)window.FindName("tbx_FeedbackCalibrationK");
        var fitB = (TextBox)window.FindName("tbx_FeedbackCalibrationB");
        var fitStatus = (TextBlock)window.FindName("tbk_FeedbackCalibrationStatus");
        string savedFitK = fitK.Text, savedFitB = fitB.Text;
        var inputOffset = (TextBox)window.FindName("tbx_DCDCInputCurrentOffset");
        var recipeCurrent = (TextBox)window.FindName("tbx_RecipeSeq1_Current");
        string savedPeak = peak.Text, savedStep = step.Text, savedTarget = target.Text;
        string savedSeqCurrent = seqCurrent.Text, savedSeqTime = seqTime.Text;
        string savedK = kInput.Text, savedB = bInput.Text, savedOffset = inputOffset.Text, savedRecipe = recipeCurrent.Text;
        string savedSideHint = sideHint.Text, savedMonitorHint = monitorHint.Text;
        string[] loadFields = { "tbk_LoadCurrentCurrent", "tbk_LoadTargetCurrent", "tbk_LoadCurrentPower", "tbk_LoadMaxPower", "tbk_LoadLockCurrent" };
        string[] savedLoadFields = loadFields.Select(name => ((TextBlock)window.FindName(name)).Text).ToArray();
        var powerValues = (ObservableCollection<double>)Get(window, "_inputPowerValues")!;
        var two = ProtocolConstants.InputShuntMode.Shunt2mOhm;
        var oneAndHalf = ProtocolConstants.InputShuntMode.Shunt1p5mOhm;
        var orange = Color.FromRgb(0xE6, 0x51, 0x00);
        string Text(string name) => ((TextBlock)window.FindName(name)).Text;
        string SeqText(int index) => ((TextBox)window.FindName($"tbx_Seq{index}_Current")).Text;
        void ClickApply() => apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Program.Check(combo.SelectedIndex == 0 && ProtocolConstants.InputShunt == two && banner.Text.Contains("2mΩ") &&
            hint.Text.Contains("2mΩ") && monitorHint.Text.Contains("2mΩ") && !sideHint.Text.Contains("尚未生效") &&
            fitHint.Text.Contains("2mΩ") && fitHint.Text.Contains("反馈电流标定"),
            "input shunt UI starts at 2mOhm without conversion");

        // 只选不应用：提醒尚未生效，运行值和各处提示仍是 2mΩ。
        combo.SelectedIndex = 1;
        Program.Check(sideHint.Text.Contains("尚未生效") && sideHint.Text.Contains("1.5mΩ") &&
            ((SolidColorBrush)sideHint.Foreground).Color == orange && ProtocolConstants.InputShunt == two &&
            banner.Text.Contains("2mΩ") && monitorHint.Text.Contains("2mΩ") && hint.Text.Contains("2mΩ") &&
            fitHint.Text.Contains("2mΩ"),
            "selecting a shunt without applying only flags it as not yet active");

        int prompts = 0;
        string? message = null;
        Set(window, "_inputShuntConfirm", (Func<string, string, bool>)((_, text) => { prompts++; message = text; return false; }));
        fitK.Text = "0.9712"; fitB.Text = "-0.2675";
        powerValues.Add(7.0);
        ClickApply();
        Program.Check(message != null && message.Contains("1.5mΩ") && message.Contains("0.75") &&
            message.Contains("选错会使实际电流偏差") && message.Contains("重新标定") && message.Contains("标定 k、b") &&
            message.Contains("0x0302") && message.Contains("0x0303") &&
            message.Contains("连接设备后请先读取整套电流参数") && !message.Contains("正在拉载"),
                "shunt change confirm states the effect, the wrong-spec risk, the recalibration of both calibration groups and what is cleared");
        Program.Check(message!.Contains("等旧口径读数"), "shunt change confirm says stale readings are cleared as well");
        Program.Check(ProtocolConstants.InputShunt == two && combo.SelectedIndex == 0 && sideHint.Text == savedSideHint &&
            peak.Text == savedPeak && step.Text == savedStep && target.Text == savedTarget && seqCurrent.Text == savedSeqCurrent &&
            kInput.Text == savedK && bInput.Text == savedB && inputOffset.Text == savedOffset && recipeCurrent.Text == savedRecipe &&
            fitK.Text == "0.9712" && fitB.Text == "-0.2675" &&
            loadFields.Select((name, i) => Text(name) == savedLoadFields[i]).All(equal => equal) && powerValues.Count == 1 &&
            vm.StatusMessage.Contains("已取消切换"),
            "cancelling the shunt change keeps 2mOhm, the selection and every setting");

        // 设备处于拉载流程中（进行中、暂停、锁定成功，且 0xF2 上报未过期）：弹窗追加一句说明。
        var savedLoadStatusAt = Get(window, "_lastLoadStatusAt");
        foreach (var state in new byte[] { 0x01, 0x03, 0x05 })
        {
            // 每次点击前都刷新上报时间：新鲜度窗口只有 3 秒，避免机器偶发卡顿造成误报。
            Set(window, "_lastLoadStatusAt", Environment.TickCount64);
            Set(window, "_lastLoadState", state); combo.SelectedIndex = 1; ClickApply();
            Program.Check(message!.Contains("设备处于拉载流程中"), $"shunt change confirm warns while the load is in state 0x{state:X2}");
        }
        // 拉载已结束，或 0xF2 已过期（超过 3 秒没有上报）：不再出现。
        Set(window, "_lastLoadState", (byte)0x02); combo.SelectedIndex = 1; ClickApply();
        Program.Check(!message!.Contains("拉载流程"), "shunt change confirm has no loading warning after the load finished");
        Set(window, "_lastLoadState", (byte)0x01); Set(window, "_lastLoadStatusAt", Environment.TickCount64 - 4000);
        combo.SelectedIndex = 1; ClickApply();
        Program.Check(!message!.Contains("拉载流程"), "shunt change confirm drops the loading warning once the load report is stale");
        Set(window, "_lastLoadState", (byte)0);
        Set(window, "_lastLoadStatusAt", savedLoadStatusAt);

        // 固件升级进行中：不允许切换，也不弹确认。
        prompts = 0;
        Set(window, "_upgradePrecheckMode", true);
        combo.SelectedIndex = 1; ClickApply();
        Program.Check(prompts == 0 && ProtocolConstants.InputShunt == two && combo.SelectedIndex == 0 &&
            vm.StatusMessage.Contains("固件升级操作进行中"), "shunt change is refused while a firmware upgrade is busy");
        Set(window, "_upgradePrecheckMode", false);

        // 确认切换：保存，并清空界面上所有旧口径的电流值。
        peak.Text = "12.5"; step.Text = "0.3"; target.Text = "20.0";
        for (int i = 1; i <= 15; i++) ((TextBox)window.FindName($"tbx_Seq{i}_Current")).Text = (i / 10.0).ToString("0.0");
        kInput.Text = "1.2"; bInput.Text = "-0.5"; inputOffset.Text = "0.3"; recipeCurrent.Text = "45.6";
        fitK.Text = "0.9712"; fitB.Text = "-0.2675";
        ((TextBox)window.FindName("tbx_RecipeSeq15_Current")).Text = "9.9";
        foreach (string name in loadFields) ((TextBlock)window.FindName(name)).Text = "12.3";
        vm.DCDCInputCurrent = "12.3";
            Set(window, "_currentInputCurrent", 12.3); Set(window, "_currentInputVoltage", 10.0);
            powerValues.Clear(); powerValues.Add(123.0);
        Set(window, "_inputShuntConfirm", (Func<string, string, bool>)((_, _) => true));
        combo.SelectedIndex = 1; ClickApply();
        Program.Check(ProtocolConstants.InputShunt == oneAndHalf && combo.SelectedIndex == 1 &&
            File.ReadAllText(InputShuntSettings.StoragePath).Contains("Shunt1p5mOhm"),
            "confirmed shunt change applies and saves 1.5mOhm");
        Program.Check(vm.StatusMessage.Contains("已切换为 1.5mΩ") && vm.StatusMessage.Contains("已保存到本机") &&
            vm.StatusMessage.Contains("连接设备后请先读取整套电流参数"),
            "shunt change status names the new spec, the save and the reread reminder");
        bool rowsCleared = peak.Text == "" && step.Text == "" && target.Text == "";
        for (int i = 1; i <= 15; i++) if (SeqText(i) != "") rowsCleared = false;
        Program.Check(rowsCleared && seqTime.Text == savedSeqTime, "shunt change clears every current setpoint row but keeps times");
        Program.Check(kInput.Text == "" && bInput.Text == "" && calStatus.Text.Contains("重新读取"),
            "shunt change clears stale calibration k/b and asks to reread");
        Program.Check(fitK.Text == "" && fitB.Text == "" && fitStatus.Text.Contains("重新读取"),
            "shunt change also clears the 0x0303 calibration k/b and asks to reread");
        Program.Check(inputOffset.Text == "0", "shunt change resets the typed input current offset");
        Program.Check(loadFields.All(name => Text(name) == "--"), "shunt change blanks the load status currents and power");
        Program.Check(Enumerable.Range(1, 15).All(i => ((TextBox)window.FindName($"tbx_RecipeSeq{i}_Current")).Text == "0"),
            "shunt change zeroes the hidden recipe currents");
        Program.Check(vm.DCDCInputCurrent == "--" && (double)Get(window, "_currentInputCurrent")! == 0 &&
            (double)Get(window, "_currentInputVoltage")! == 0 && powerValues.Count == 0,
            "shunt change blanks the monitor reading and the power chart history");
        Program.Check(banner.Text.Contains("1.5mΩ") && banner.Text.Contains("0.75") && hint.Text.Contains("0.75") &&
            hint.Text.Contains("重新标定") && ((SolidColorBrush)bannerBorder.BorderBrush).Color == Color.FromRgb(0xFF, 0x98, 0x00),
            "shunt change switches the current-settings banner and calibration hint to 1.5mOhm");
        Program.Check(fitHint.Text.Contains("1.5mΩ") && fitHint.Text.Contains("0.75") && fitHint.Text.Contains("重新标定") &&
            fitHint.Text.Contains("反馈电流标定"),
            "shunt change gives the 0x0303 calibration the same 1.5mOhm rule as 0x0302");
        Program.Check(monitorHint.Text.Contains("1.5mΩ") && monitorHint.Text.Contains("4/3") &&
            ((SolidColorBrush)monitorHint.Foreground).Color == orange && sideHint.Text == savedSideHint,
            "shunt change marks the monitoring page and clears the pending hint");

        seqCurrent.Text = "5.0"; fitK.Text = "1";
        prompts = 0;
        Set(window, "_inputShuntConfirm", (Func<string, string, bool>)((_, _) => { prompts++; return true; }));
        ClickApply();
        Program.Check(prompts == 0 && ProtocolConstants.InputShunt == oneAndHalf && seqCurrent.Text == "5.0" && fitK.Text == "1",
            "applying the already active shunt neither prompts nor clears settings");

        combo.SelectedIndex = 0; ClickApply();
        Program.Check(ProtocolConstants.InputShunt == two && File.ReadAllText(InputShuntSettings.StoragePath).Contains("Shunt2mOhm") &&
            ((SolidColorBrush)bannerBorder.BorderBrush).Color == Color.FromRgb(0xBD, 0xBD, 0xBD) &&
            monitorHint.Text == savedMonitorHint && vm.StatusMessage.Contains("已切换为 2mΩ") && fitHint.Text.Contains("2mΩ"),
            "switching back restores and saves 2mOhm with the neutral banner and monitor note");

        // 保存失败：规格本次仍生效，状态栏如实说明未保存。
        string livePath = InputShuntSettings.StoragePath;
        string blocker = Path.Combine(Path.GetDirectoryName(livePath)!, "blocked");
        File.WriteAllText(blocker, "not a directory");
        InputShuntSettings.StoragePath = Path.Combine(blocker, "input-shunt-mode.json");
        try
        {
            combo.SelectedIndex = 1; ClickApply();
            Program.Check(ProtocolConstants.InputShunt == oneAndHalf && vm.StatusMessage.Contains("已切换为 1.5mΩ") &&
                vm.StatusMessage.Contains("保存失败") && !vm.StatusMessage.Contains("已保存到本机"),
                "shunt change stays effective when saving fails and the status says so");
        }
        finally
        {
            File.Delete(blocker);
            InputShuntSettings.StoragePath = livePath;
            ProtocolConstants.TrySetInputShunt(two);
        }

        Set(window, "_inputShuntConfirm", null);
        peak.Text = savedPeak; step.Text = savedStep; target.Text = savedTarget; seqCurrent.Text = savedSeqCurrent;
        kInput.Text = savedK; bInput.Text = savedB; inputOffset.Text = savedOffset; recipeCurrent.Text = savedRecipe;
        fitK.Text = savedFitK; fitB.Text = savedFitB;
        for (int i = 0; i < loadFields.Length; i++) ((TextBlock)window.FindName(loadFields[i])).Text = savedLoadFields[i];
        powerValues.Clear();
        Call(window, "RenderInputShuntMode");
    }

    /// <summary>已连接时的 1.5mΩ 收发换算、标定 b 换算，以及切换后的自动重读。</summary>
    private static void CheckInputShuntCurrents(MainWindow window, MainViewModel vm, FakeSerial serial)
    {
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void Receive(byte function, byte[] data)
        {
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, function, data)); Pump();
        }
        /* 发送会经 OnFrameSent 推进共享门禁；每次主动发送前把门禁复位到可发送状态。 */
        void Ready()
        {
            Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
            Set(window, "_awaitingStackInfo", false);
        }
        string Text(string name) => ((TextBlock)window.FindName(name)).Text;
        var combo = (ComboBox)window.FindName("cbx_InputShuntMode");
        var apply = (Button)window.FindName("btn_ApplyInputShuntMode");
        var peak = (TextBox)window.FindName("tbx_LoadPeakCurrent");
        var step = (TextBox)window.FindName("tbx_LoadCurrentStep");
        var seqCurrent = (TextBox)window.FindName("tbx_Seq1_Current");
        var seqTime = (TextBox)window.FindName("tbx_Seq1_Time");
        var oneAndHalf = ProtocolConstants.InputShuntMode.Shunt1p5mOhm;
        var two = ProtocolConstants.InputShuntMode.Shunt2mOhm;
        // 用可控时钟的写入会话避免真实等待迟到ACK静默窗口；每次写入后直接复位。
        long now = 10000;
        var writes = new ParameterWriteSession(f => (bool)Call(window, "SendFrame", f)!, () => true, () => now);
        var calibration = (CurrentCalibrationSession)Get(window, "_currentCalibration")!;
        var kInput = (TextBox)window.FindName("tbx_CurrentCalibrationK");
        var bInput = (TextBox)window.FindName("tbx_CurrentCalibrationB");
        var calStatus = (TextBlock)window.FindName("tbk_CurrentCalibrationStatus");
        // 0x0303 反馈电流标定：与 0x0302 走同一条采样电阻换算，输入框和会话各自独立。
        var feedback = (CurrentCalibrationSession)Get(window, "_feedbackCalibration")!;
        var fitK = (TextBox)window.FindName("tbx_FeedbackCalibrationK");
        var fitB = (TextBox)window.FindName("tbx_FeedbackCalibrationB");
        var fitStatus = (TextBlock)window.FindName("tbk_FeedbackCalibrationStatus");
        var inputOffset = (TextBox)window.FindName("tbx_DCDCInputCurrentOffset");
        var powerValues = (ObservableCollection<double>)Get(window, "_inputPowerValues")!;
        var timeValues = (ObservableCollection<DateTime>)Get(window, "_timeValues")!;
        // 记录进入本段时的界面与监控状态，结束时恢复，供随后的可选呈现从干净状态开始。
        string savedPeak = peak.Text, savedStep = step.Text, savedSeqCurrent = seqCurrent.Text, savedSeqTime = seqTime.Text;
        string savedDcdcCurrent = vm.DCDCInputCurrent, savedOffset = inputOffset.Text;
        double savedCurrent = (double)Get(window, "_currentInputCurrent")!, savedVoltage = (double)Get(window, "_currentInputVoltage")!;
        int savedPowerPoints = powerValues.Count, savedTimePoints = timeValues.Count;
        try
        {
            Call(window, "ResetFirmwareMainSession");
            Set(window, "_isSerialOpen", true); vm.IsConnected = true; vm.DeviceAddress = "2";
            Set(window, "_parameterWrite", writes);
            // 查询跟踪器同样用可控时钟：切换规格后界面大面积重绘，真实时钟下重绘一旦超过应答窗口，
            // 刚发出的整组重读会被定时器判成超时并点亮迟到应答窗口，紧接着的操作就会被门禁间歇性拒绝。
            Set(window, "_ordinaryQueries", new OrdinaryQueryTracker(() => now));
            serial.SendBlocked = f => ((StandbyPeriodSession)Get(window, "_standbyPeriod")!).Blocks(f) ||
                ((CurrentCalibrationSession)Get(window, "_currentCalibration")!).Blocks(f) ||
                ((CurrentCalibrationSession)Get(window, "_feedbackCalibration")!).Blocks(f) || writes.Blocks(f) ||
                ((OrdinaryQueryTracker)Get(window, "_ordinaryQueries")!).Blocks(f);
            serial.OnSend = f => Call(window, "OnFrameSent", f);
            serial.FailSend = false; serial.Sent.Clear();

            // 已连接时切换：清空旧口径设定值，并自动重读整套电流参数。
            Set(window, "_inputShuntConfirm", (Func<string, string, bool>)((_, _) => true));
            combo.SelectedIndex = 1; apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(ProtocolConstants.InputShunt == oneAndHalf && serial.Sent.Count == 3 &&
                serial.Sent.All(f => f[3] == 0x0A) && serial.Sent.Select(f => f[6]).SequenceEqual(new byte[] { 1, 2, 3 }),
                "shunt change on an open port rereads the whole current parameter set");
            Program.Check(peak.Text == "" && step.Text == "" && seqCurrent.Text == "", "shunt change clears stale setpoints before rereading");
            byte[] sequenceBack = { 5, 1, 0, 0x01, 0x2C, 0x00, 0x64 };
            byte[] controlBack = { 5, 2, 0, 0x01, 0x2C, 0x03, 0xE8, 1, 0x00, 0x50, 0x00, 0x05 };
            byte[] startupBack = { 5, 3, 0, 3, 0x00, 0x0F, 0x00, 0x3C };
            Receive(0x8A, sequenceBack); Receive(0x8A, controlBack); Receive(0x8A, startupBack);
            Program.Check(seqCurrent.Text == (40.0).ToString("0.0") && peak.Text == (40.0).ToString("0.0") &&
                step.Text == (0.7).ToString("0.0") &&
                ((TextBox)window.FindName("tbx_LoadMinVoltage")).Text == (8.0).ToString("0.0") &&
                ((TextBox)window.FindName("tbx_LoadLockFactor")).Text == (1.000).ToString("0.000"),
                "1.5mOhm readback shows actual amps for sequence, peak and step but not voltage or lock factor");

            // 下发：时序表。
            seqCurrent.Text = "40.0"; seqTime.Text = "1.00";
            Ready(); Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
            byte[] sent = serial.Sent[^1];
            Program.Check(sent[3] == 0x04 && sent[7] == 1 && sent[8] == 0x01 && sent[9] == 0x2C && sent[10] == 0x00 && sent[11] == 0x64,
                "1.5mOhm sequence write sends 40.0A as wire 30.0A");
            writes.Reset(); now += 3000;
            seqCurrent.Text = "66.8"; int before = serial.Sent.Count; Ready();
            Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
            Program.Check(serial.Sent.Count == before && !writes.IsBusy, "1.5mOhm sequence rejects 66.8A");
            seqCurrent.Text = "66.7"; Ready();
            Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
            Program.Check(serial.Sent.Count == before + 1 && serial.Sent[^1][8] == 0x01 && serial.Sent[^1][9] == 0xF4,
                "1.5mOhm sequence sends 66.7A as the firmware limit 50.0A");
            writes.Reset(); now += 3000;

            // 下发：运行参数（峰值电流、电流步长）。
            peak.Text = "40.0";
            ((TextBox)window.FindName("tbx_LoadLockFactor")).Text = "0.900";
            ((TextBox)window.FindName("tbx_LoadMinVoltage")).Text = "8.0";
            step.Text = "0.5";
            ((CheckBox)window.FindName("chk_LoadLockFlag")).IsChecked = false;
            Ready(); before = serial.Sent.Count;
            Call(window, "btn_SetLoadControlParams_Click", window, new RoutedEventArgs());
            sent = serial.Sent[^1];
            Program.Check(serial.Sent.Count == before + 1 && sent[3] == 0x04 && sent[5] == 0x05 && sent[6] == 0x02 &&
                sent[7] == 0x01 && sent[8] == 0x2C && sent[9] == 0x03 && sent[10] == 0x84 && sent[11] == 0x00 &&
                sent[12] == 0x00 && sent[13] == 0x50 && sent[14] == 0x00 && sent[15] == 0x04,
                "1.5mOhm control write scales peak 40.0A and step 0.5A but leaves lock factor and voltage");
            writes.Reset(); now += 3000;
            peak.Text = "66.8"; before = serial.Sent.Count; Ready();
            Call(window, "btn_SetLoadControlParams_Click", window, new RoutedEventArgs());
            Program.Check(serial.Sent.Count == before && !writes.IsBusy, "1.5mOhm control write rejects 66.8A");
            peak.Text = "66.7"; Ready();
            Call(window, "btn_SetLoadControlParams_Click", window, new RoutedEventArgs());
            Program.Check(serial.Sent.Count == before + 1 && serial.Sent[^1][7] == 0x01 && serial.Sent[^1][8] == 0xF4,
                "1.5mOhm control write sends 66.7A as the firmware limit 50.0A");
            writes.Reset(); now += 3000;

            // 下发：手动目标电流。
            var target = (TextBox)window.FindName("tbx_TargetCurrent"); target.Text = "40.0";
            Ready(); before = serial.Sent.Count;
            Call(window, "btn_LoadSetCurrent_Click", window, new RoutedEventArgs());
            sent = serial.Sent[^1];
            Program.Check(serial.Sent.Count == before + 1 && sent[3] == 0x04 && sent[5] == 0x05 && sent[6] == 0x04 &&
                sent[7] == 0x15 && sent[8] == 0x01 && sent[9] == 0x2C,
                "1.5mOhm manual target sends 40.0A as wire 30.0A");
            Receive(0x82, new byte[] { 0 });
            Program.Check(Get(window, "_pendingLoadManualCmd") == null, "1.5mOhm manual target completes on 0x82");
            target.Text = "66.8"; before = serial.Sent.Count; Ready();
            Call(window, "btn_LoadSetCurrent_Click", window, new RoutedEventArgs());
            Program.Check(serial.Sent.Count == before && Get(window, "_pendingLoadManualCmd") == null,
                "1.5mOhm manual target rejects 66.8A without a pending command");
            target.Text = "66.7"; before = serial.Sent.Count; Ready();
            Call(window, "btn_LoadSetCurrent_Click", window, new RoutedEventArgs());
            Program.Check(serial.Sent.Count == before + 1 && serial.Sent[^1][8] == 0x01 && serial.Sent[^1][9] == 0xF4,
                "1.5mOhm manual target sends 66.7A as the firmware limit 50.0A");
            Receive(0x82, new byte[] { 0 });

            // 上报：电堆信息（监控页、标定页读数、功率图共用）与拉载状态。
            byte[] stack = new byte[26]; stack[8] = 100; stack[9] = 0x01; stack[10] = 0x2C; stack[14] = 99;
            Receive(0x87, stack);
            Program.Check(vm.DCDCInputCurrent == (40.0).ToString("F1") && vm.DCDCOutputCurrent == (9.9).ToString("F1") &&
                (double)Get(window, "_currentInputCurrent")! == 40.0 && (double)Get(window, "_currentInputVoltage")! == 10.0,
                "1.5mOhm monitoring shows actual input current for display and the power chart");
            byte[] load = new byte[14];
            load[1] = 0x01; load[2] = 0x2C; load[3] = 0x01; load[4] = 0x7C; load[5] = 0x00; load[6] = 0x64;
            load[7] = 0x0B; load[8] = 0xB8; load[9] = 0x0B; load[10] = 0xB8; load[11] = 0x00; load[12] = 0x96; load[13] = 0x05;
            Receive(0xF2, load);
            Program.Check(Text("tbk_LoadCurrentCurrent") == (40.0).ToString("F1") &&
                Text("tbk_LoadTargetCurrent") == (50.7).ToString("F1") &&
                Text("tbk_LoadCurrentVoltage") == (10.0).ToString("F1") &&
                Text("tbk_LoadCurrentPower") == (400.0).ToString("F1") &&
                Text("tbk_LoadMaxPower") == (400.0).ToString("F1") &&
                Text("tbk_LoadLockCurrent") == (20.0).ToString("F1"),
                "1.5mOhm load status scales input current and power but not voltage");
            // 0xF2 的状态码（锁定成功）进入拉载状态记录，供切换确认弹窗判断设备是否处于拉载流程中。
            Program.Check((byte)Get(window, "_lastLoadState")! == 0x05, "load status report records the load state for the shunt confirm");

            // 标定：界面 b=-4 → 线上 b=-3，回读仍显示 -4。
            var wireCal = new FCU_氢燃料电池控.Models.CurrentCalibration(1, -3);
            kInput.Text = "1"; bInput.Text = "-4"; Ready();
            ((Button)window.FindName("btn_WriteCurrentCalibration")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(serial.Sent[^1].SequenceEqual(CurrentCalibrationProtocol.Write(2, wireCal)),
                "1.5mOhm calibration writes b=-4 as wire b=-3");
            Receive(0x82, new byte[] { 0 });
            Receive(0x8A, new byte[] { 3, 2, 0 }.Concat(CurrentCalibrationProtocol.Write(2, wireCal)[7..15]).ToArray());
            Program.Check(calibration.Verified && kInput.Text == "1" && bInput.Text == "-4",
                "1.5mOhm calibration readback shows b in actual amps");
            kInput.Text = "1"; bInput.Text = "0";

            // 0x0303 反馈电流标定与 0x0302 同一换算：界面 b=-4 → 线上 b=-3（k 不变），回读还原为 -4；两组输入框和会话互不干扰。
            int loadEpoch = calibration.Epoch;
            fitK.Text = "0.9712"; fitB.Text = "-4"; Ready();
            ((Button)window.FindName("btn_WriteFeedbackCalibration")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var fitWire = new FCU_氢燃料电池控.Models.CurrentCalibration(0.9712f, -3);
            Program.Check(serial.Sent[^1].SequenceEqual(CurrentCalibrationProtocol.Write(2, fitWire, CurrentCalibrationDefinition.Feedback)),
                "1.5mOhm feedback calibration writes b=-4 as wire b=-3 with the 0x0303 id");
            Receive(0x82, new byte[] { 0 });
            Receive(0x8A, new byte[] { 3, 3, 0 }.Concat(CurrentCalibrationProtocol.Write(2, fitWire, CurrentCalibrationDefinition.Feedback)[7..15]).ToArray());
            // G9 显示保证 float32 往返：k 按数值比较，b=-4 可精确表示才按字符串比较。
            Program.Check(feedback.Verified && float.Parse(fitK.Text, System.Globalization.CultureInfo.InvariantCulture) == 0.9712f &&
                fitB.Text == "-4" && kInput.Text == "1" && bInput.Text == "0" && calibration.Epoch == loadEpoch,
                "1.5mOhm feedback calibration readback shows b in actual amps and leaves 0x0302 boxes untouched");
            fitK.Text = "1"; fitB.Text = "0";

            // 切回 2mΩ：设备刚上报锁定成功，弹窗带「设备处于拉载流程中」；再次清空并重读。
            // 监控读数、功率图、拉载状态面板、输入偏差、两组标定框里的旧口径值全部置空。
            peak.Text = "40.0"; seqCurrent.Text = "40.0";
            inputOffset.Text = "0.3"; fitK.Text = "0.9712"; fitB.Text = "-0.2675";
            powerValues.Add(400.0);
            Receive(0xF2, load);
            string? switchBackMessage = null;
            Set(window, "_inputShuntConfirm", (Func<string, string, bool>)((_, text) => { switchBackMessage = text; return true; }));
            before = serial.Sent.Count;
            combo.SelectedIndex = 0; apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(switchBackMessage != null && switchBackMessage.Contains("设备处于拉载流程中"),
                "shunt change confirm warns while the device reports an active load");
            Program.Check(ProtocolConstants.InputShunt == two && serial.Sent.Count == before + 3 &&
                serial.Sent.TakeLast(3).All(f => f[3] == 0x0A) &&
                serial.Sent.TakeLast(3).Select(f => f[6]).SequenceEqual(new byte[] { 1, 2, 3 }),
                "switching back to 2mOhm rereads the current parameters again");
            Program.Check(peak.Text == "" && seqCurrent.Text == "", "switching back also clears stale setpoints");
            Program.Check(vm.DCDCInputCurrent == "--" && (double)Get(window, "_currentInputCurrent")! == 0 && powerValues.Count == 0 &&
                inputOffset.Text == "0" && kInput.Text == "" && bInput.Text == "" && calStatus.Text.Contains("重新读取") &&
                fitK.Text == "" && fitB.Text == "" && fitStatus.Text.Contains("重新读取") &&
                Get(window, "_lastStackInfoAt") == null && Text("tbk_StackDataStatus").Contains("尚未收到") &&
                new[] { "tbk_LoadCurrentCurrent", "tbk_LoadTargetCurrent", "tbk_LoadCurrentPower", "tbk_LoadMaxPower", "tbk_LoadLockCurrent" }
                    .All(name => Text(name) == "--"),
                "switching shunt blanks monitor readings, load status currents, the chart, the typed offset and calibration boxes");
            Receive(0x8A, sequenceBack); Receive(0x8A, controlBack); Receive(0x8A, startupBack);
            Receive(0x87, stack);
            Program.Check(seqCurrent.Text == (30.0).ToString("0.0") && peak.Text == (30.0).ToString("0.0") &&
                step.Text == (0.5).ToString("0.0") && vm.DCDCInputCurrent == (30.0).ToString("F1"),
                "2mOhm readback and monitoring return to firmware units");

            // 跨模式：2mΩ 下读回设备里存的线上 b=-3（显示 -3）；切到 1.5mΩ 后标定框被清空，
            // 直接点写入被拒绝；重新读取后显示实际口径的 -4。
            var readCalibration = (Button)window.FindName("btn_ReadCurrentCalibration");
            var writeCalibration = (Button)window.FindName("btn_WriteCurrentCalibration");
            var stored = new FCU_氢燃料电池控.Models.CurrentCalibration(1, -3);
            byte[] storedFrame = ProtocolHandler.BuildRequestFrame(2, 0x8A,
                new byte[] { 3, 2, 0 }.Concat(CurrentCalibrationProtocol.Write(2, stored)[7..15]).ToArray());
            Ready(); readCalibration.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Call(window, "OnFrameReceived", storedFrame); Pump();
            Program.Check(!calibration.IsBusy && kInput.Text == "1" && bInput.Text == "-3",
                "2mOhm calibration readback shows the stored wire b as typed");
            combo.SelectedIndex = 1; apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(ProtocolConstants.InputShunt == oneAndHalf && kInput.Text == "" && bInput.Text == "" &&
                calStatus.Text.Contains("重新读取"), "shunt change clears calibration boxes that still hold the old-scale b");
            Receive(0x8A, sequenceBack); Receive(0x8A, controlBack); Receive(0x8A, startupBack);
            Ready(); before = serial.Sent.Count;
            writeCalibration.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(serial.Sent.Count == before && !calibration.IsBusy && calStatus.Text.Contains("有限"),
                "1.5mOhm calibration write is refused while the boxes are empty after a shunt change");
            Ready(); readCalibration.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Call(window, "OnFrameReceived", storedFrame); Pump();
            Program.Check(!calibration.IsBusy && kInput.Text == "1" && bInput.Text == "-4",
                "1.5mOhm calibration reread shows the stored wire b=-3 as actual b=-4");

            // 0x0303 跨模式：在途读取的结果属于旧口径。回读已到RX但尚未派发时切换规格，会话随切换复位，
            // 排队中的旧回读不得回填已清空的输入框；2mΩ 下重读显示线上原值。
            var feedbackStored = new FCU_氢燃料电池控.Models.CurrentCalibration(1, -3);
            byte[] feedbackStoredFrame = ProtocolHandler.BuildRequestFrame(2, 0x8A,
                new byte[] { 3, 3, 0 }.Concat(CurrentCalibrationProtocol.Write(2, feedbackStored, CurrentCalibrationDefinition.Feedback)[7..15]).ToArray());
            var readFeedback = (Button)window.FindName("btn_ReadFeedbackCalibration");
            var writeFeedback = (Button)window.FindName("btn_WriteFeedbackCalibration");
            Ready(); readFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Call(window, "OnFrameReceived", feedbackStoredFrame); // 已到RX，尚未派发到界面
            combo.SelectedIndex = 0; apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Program.Check(ProtocolConstants.InputShunt == two && !feedback.IsBusy && fitK.Text == "" && fitB.Text == "" &&
                fitStatus.Text.Contains("重新读取"), "shunt switch resets an in-flight feedback calibration and drops its queued readback");
            Receive(0x8A, sequenceBack); Receive(0x8A, controlBack); Receive(0x8A, startupBack);
            Ready(); readFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Call(window, "OnFrameReceived", feedbackStoredFrame); Pump();
            Program.Check(!feedback.IsBusy && fitK.Text == "1" && fitB.Text == "-3",
                "2mOhm feedback calibration readback shows the stored wire b as typed");
            combo.SelectedIndex = 1; apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(ProtocolConstants.InputShunt == oneAndHalf && fitK.Text == "" && fitB.Text == "" &&
                fitStatus.Text.Contains("重新读取"), "shunt change clears 0x0303 calibration boxes that still hold the old-scale b");
            Receive(0x8A, sequenceBack); Receive(0x8A, controlBack); Receive(0x8A, startupBack);
            Ready(); before = serial.Sent.Count;
            writeFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(serial.Sent.Count == before && !feedback.IsBusy && fitStatus.Text.Contains("有限"),
                "1.5mOhm feedback calibration write is refused while the boxes are empty after a shunt change");
            Ready(); readFeedback.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Call(window, "OnFrameReceived", feedbackStoredFrame); Pump();
            Program.Check(!feedback.IsBusy && fitK.Text == "1" && fitB.Text == "-4",
                "1.5mOhm feedback calibration reread shows the stored wire b=-3 as actual b=-4");
            fitK.Text = "1"; fitB.Text = "0";

            // 监控重置（断线、换目标）会清掉拉载状态记录：之后的切换弹窗不再带拉载说明。
            Call(window, "ResetMonitoring");
            Program.Check((byte)Get(window, "_lastLoadState")! == 0, "monitoring reset clears the recorded load state");
            string? afterResetMessage = null;
            Set(window, "_inputShuntConfirm", (Func<string, string, bool>)((_, text) => { afterResetMessage = text; return false; }));
            combo.SelectedIndex = 0; apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Check(afterResetMessage != null && !afterResetMessage.Contains("拉载流程") &&
                ProtocolConstants.InputShunt == oneAndHalf,
                "shunt change confirm has no loading warning after monitoring reset");
        }
        finally
        {
            // 恢复到 2mΩ 的默认界面状态，供随后的可选呈现使用：标定框回到中性默认值，
            // 文本框与监控读数恢复为本段开始时的值。
            ProtocolConstants.TrySetInputShunt(ProtocolConstants.InputShuntMode.Shunt2mOhm);
            Call(window, "RenderInputShuntMode");
            kInput.Text = "1"; bInput.Text = "0";
            fitK.Text = "1"; fitB.Text = "0";
            peak.Text = savedPeak; step.Text = savedStep; seqCurrent.Text = savedSeqCurrent; seqTime.Text = savedSeqTime;
            inputOffset.Text = savedOffset;
            vm.DCDCInputCurrent = savedDcdcCurrent;
            Set(window, "_currentInputCurrent", savedCurrent); Set(window, "_currentInputVoltage", savedVoltage);
            while (powerValues.Count > savedPowerPoints) powerValues.RemoveAt(powerValues.Count - 1);
            while (timeValues.Count > savedTimePoints) timeValues.RemoveAt(timeValues.Count - 1);
            Set(window, "_inputShuntConfirm", null);
            Set(window, "_isSerialOpen", false);
            Set(window, "_parameterWrite", new ParameterWriteSession(f => (bool)Call(window, "SendFrame", f)!, () => true));
            Set(window, "_ordinaryQueries", new OrdinaryQueryTracker());
            serial.OnSend = null; serial.FailSend = false;
        }
    }

    private static void CheckCalibrationCurrent(MainWindow window, MainViewModel vm)
    {
        var group = (FrameworkElement)window.FindName("grp_CurrentCalibration");
        DependencyObject? parent = group;
        while (parent != null && parent is not TabItem) parent = LogicalTreeHelper.GetParent(parent);
        Program.Check(parent is TabItem tab && tab.Header?.ToString() == "电流设置", "0302 calibration belongs to current settings tab");
        var fitGroup = (FrameworkElement)window.FindName("grp_FeedbackCalibration");
        DependencyObject? fitParent = fitGroup;
        while (fitParent != null && fitParent is not TabItem) fitParent = LogicalTreeHelper.GetParent(fitParent);
        Program.Check(ReferenceEquals(fitParent, parent), "0303 calibration sits in the same current settings tab");
        var tabs = (TabControl)window.FindName("MainTabControl");
        tabs.SelectedItem = parent;
        var display = (TextBlock)window.FindName("tbk_CalibrationInputCurrent");
        var fitDisplay = (TextBlock)window.FindName("tbk_FeedbackCalibrationInputCurrent");
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void Report(ushort current)
        {
            byte[] data = new byte[26];
            data[9] = (byte)(current >> 8); data[10] = (byte)current;
            data[13] = 0; data[14] = 99; // 输出电流9.9A，用于排除显示错通道。
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x87, data));
            Pump();
        }
        vm.IsConnected = true;
        Pump();
        Program.Check(display.Text == "--" && fitDisplay.Text == "--", "0302/0303 current unavailable before first report");
        Report(123);
        Program.Check(display.Text == vm.DCDCInputCurrent && display.Text == (12.3).ToString("F1") &&
            display.Text != vm.DCDCOutputCurrent && fitDisplay.Text == display.Text, "0302/0303 current uses real 0x87 input current scaled by 0.1A");
        Report(245);
        Program.Check(display.Text == (24.5).ToString("F1") && fitDisplay.Text == display.Text, "0302/0303 current follows subsequent reports on the same tab");
        Report(0);
        Program.Check(display.Text == (0.0).ToString("F1") && fitDisplay.Text == display.Text, "0302/0303 current shows a valid zero reading");
        Report(123);
        vm.IsConnected = false;
        Pump();
        Program.Check(display.Text == "--" && fitDisplay.Text == "--", "0302/0303 current hides old readings when disconnected");
        vm.IsConnected = true;
        vm.DeviceAddress = "3";
        Pump();
        Program.Check(display.Text == "--" && fitDisplay.Text == "--" && vm.DCDCInputCurrent == "--", "0302/0303 current cleared when target changes");
        vm.DeviceAddress = "2";
    }

    private static void CheckParameterWrites(MainWindow window, MainViewModel vm, FakeSerial serial)
    {
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void Receive(byte function, byte[] data)
        {
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, function, data)); Pump();
        }
        var session = (ParameterWriteSession)Get(window, "_parameterWrite")!;
        var status = (TextBlock)window.FindName("tbk_ParameterWriteStatus");
        Set(window, "_isSerialOpen", true); vm.IsConnected = true; vm.DeviceAddress = "2";
        Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
        Set(window, "_awaitingStackInfo", false); serial.OnSend = null;
        // 底层发送返回false：真实时序按钮不再声称已发送。
        for (int i = 1; i <= 15; i++)
        {
            ((TextBox)window.FindName($"tbx_Seq{i}_Current")).Text = i == 15 ? "" : "5";
            ((TextBox)window.FindName($"tbx_Seq{i}_Time")).Text = i == 15 ? "" : "0.50";
        }
        serial.FailSend = true; int before = serial.Sent.Count;
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Program.Check(!session.IsBusy && !session.Verified && serial.Sent.Count == before && status.Text.Contains("发送失败"),
            "actual sequence button reports transport false without sent/success claim");
        serial.FailSend = false;
        // 用可控时钟的新会话避免真实等待3秒的迟到ACK保护窗口。
        long now = 10000;
        session = new ParameterWriteSession(f => (bool)Call(window, "SendFrame", f)!,
            () => (bool)Call(window, "CanSendParameterWrite")!, () => now);
        Set(window, "_parameterWrite", session);
        serial.SendBlocked = f => ((StandbyPeriodSession)Get(window, "_standbyPeriod")!).Blocks(f) ||
            ((CurrentCalibrationSession)Get(window, "_currentCalibration")!).Blocks(f) ||
            ((CurrentCalibrationSession)Get(window, "_feedbackCalibration")!).Blocks(f) || session.Blocks(f) ||
            ((OrdinaryQueryTracker)Get(window, "_ordinaryQueries")!).Blocks(f);
        Set(window, "_awaitingStackInfo", true); before = serial.Sent.Count;
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Program.Check(session.IsBusy && serial.Sent.Count == before && status.Text.Contains("尚未发送"),
            "actual button queues behind existing monitoring request");
        Call(window, "PollingTimer_Tick", window, EventArgs.Empty);
        Call(window, "RequestBmsCache");
        Program.Check(serial.Sent.Count == before && !(bool)Call(window, "SendFrame", ProtocolHandler.BuildRequestFrame(2, 10, new byte[] { 5, 1, 0 }))!,
            "ordinary write suppresses monitoring/cache/manual reads while draining");
        Receive(0x87, new byte[26]); session.Tick(); Call(window, "RenderParameterWrite");
        Program.Check(serial.Sent.Count == before + 1 && serial.Sent[^1][3] == 4 &&
            !((GroupBox)window.FindName("grp_LoadSequences")).IsEnabled,
            "drained telemetry allows a single write and freezes submitted input group");
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Program.Check(serial.Sent.Count == before + 1, "repeat click cannot insert second write before ACK");
        Program.Check((bool)Call(window, "SendFrame", ProtocolHandler.BuildRequestFrame(2, 9, Array.Empty<byte>()))! &&
            (bool)Call(window, "SendFrame", ProtocolHandler.BuildRequestFrame(2, 13, new byte[] { 1 }))!,
            "real transport lease preserves stack stop and BMS return");
        Receive(0x82, new byte[] { 9 });
        string failed = status.Text;
        Receive(0x87, new byte[26]); Receive(0xF2, new byte[14]); Call(window, "RenderParameterWrite");
        Program.Check(!session.IsBusy && !session.Verified && failed.Contains("存储失败") && status.Text == failed &&
            ((GroupBox)window.FindName("grp_LoadSequences")).IsEnabled,
            "save failure persists through both monitoring streams and releases group");
        // 回读出厂默认值而非5A，不得覆盖用户输入或提示保存成功。
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Receive(0x82, new byte[] { 0 });
        Program.Check(session.IsBusy && !session.Verified && serial.Sent[^1][3] == 10, "actual ACK route reads table before success");
        byte[] defaults = new byte[3 + 14 * 4]; defaults[0] = 5; defaults[1] = 1;
        for (int i = 0; i < 14; i++) { defaults[3 + i * 4 + 1] = 10; defaults[3 + i * 4 + 3] = 50; }
        Receive(0x8A, defaults);
        Program.Check(!session.Verified && status.Text.Contains("不一致") && ((TextBox)window.FindName("tbx_Seq1_Current")).Text == "5",
            "default readback cannot masquerade as successful write or overwrite edits");
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs()); Receive(0x82, new byte[] { 0 });
        for (int i = 0; i < 14; i++) defaults[3 + i * 4 + 1] = 50;
        Receive(0x8A, defaults);
        Program.Check(session.Verified && status.Text.Contains("回读一致"), "second complete sequence write can verify successfully");
        // 压力MVVM/ParameterManager同样走事务，不依赖真实打开的串口对象。
        vm.HighPressureMin = "100"; vm.HighPressureRed = "250"; vm.HighPressureYellow = "500"; vm.HighPressureMax = "5000";
        vm.LowPressureMin = "20"; vm.LowPressureMax = "100"; vm.HighPressureRange = "5000"; vm.LowPressureRange = "250";
        vm.WritePressureParamsCommand.Execute(null);
        Program.Check(session.IsBusy && serial.Sent[^1][3] == 2, "pressure VM command uses common write session");
        Receive(0x82, new byte[] { 0 }); Receive(0x8A, Convert.FromHexString("010100006400FA01F4138800140064138800FA"));
        Program.Check(session.Verified && (bool)Get(window, "_pressureParamsLoadedFromDevice")!, "pressure verified readback satisfies initial-load gate");
        // 旧会话已入站但尚未执行的ACK不能推进新的写入。
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x82, new byte[] { 0 }));
        session.Reset(); now += 3000;
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs()); before = serial.Sent.Count; Pump();
        Program.Check(session.IsBusy && serial.Sent.Count == before && !session.Verified,
            "queued previous write ACK cannot request readback for new epoch");
        now += 3000; session.Tick(); Call(window, "RenderParameterWrite");
        Program.Check(!session.IsBusy && status.Text.Contains("超时"), "actual integration exposes missing ACK timeout");
        now += 3000;
        session.Reset();
        Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
        serial.OnSend = f => Call(window, "OnFrameSent", f); // 与真实 SerialPortManager.FrameSent 的统一接线相同。
        Call(window, "SendFrame", ProtocolHandler.BuildRequestFrame(2, 7, Array.Empty<byte>()));
        before = serial.Sent.Count;
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Program.Check(session.IsBusy && (bool)Get(window, "_awaitingStackInfo")! && serial.Sent.Count == before,
            "manual07 observed at real send event prevents immediate parameter write");
        Receive(0x87, new byte[26]); session.Tick();
        Receive(0x82, new byte[] { 2 });
        Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
        Call(window, "SendReadConfigCommand", (byte)2, (byte)5, (byte)1, (byte)0);
        before = serial.Sent.Count;
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        System.Threading.Thread.Sleep(400); session.Tick();
        Program.Check(session.IsBusy && serial.Sent.Count == before, "unanswered0A longer than350ms still prevents write");
        Receive(0x8A, defaults); session.Tick();
        Program.Check(session.IsBusy && !session.Verified && serial.Sent.Count == before + 1 && serial.Sent[^1][3] == 4,
            "old config response must drain before write and cannot verify new parameters");
        Receive(0x82, new byte[] { 0 }); Receive(0x8A, defaults);
        Program.Check(session.Verified, "new post-ACK readback verifies after old query has drained");
        ((TextBox)window.FindName("tbx_Seq1_Current")).Text = "7";
        serial.OnSend = f =>
        {
            if (f[3] == 10 && !session.IsBusy)
                Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x8A, defaults));
            Call(window, "OnFrameSent", f);
        };
        Call(window, "SendReadConfigCommand", (byte)2, (byte)5, (byte)1, (byte)0); Pump();
        Program.Check(((TextBox)window.FindName("tbx_Seq1_Current")).Text == (5.0).ToString("0.0"),
            "RX arriving before FrameSent observer still matches query in Dispatcher callback");
        ((TextBox)window.FindName("tbx_Seq1_Current")).Text = "5";
        serial.OnSend = f => Call(window, "OnFrameSent", f);
        // RX先到并排队，UI事件尚未返回时又开始写入：旧回包仍须完成排空，不能覆盖编辑。
        Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
        ((TextBox)window.FindName("tbx_Seq1_Current")).Text = "7";
        Call(window, "SendReadConfigCommand", (byte)2, (byte)5, (byte)1, (byte)0);
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x8A, defaults));
        Set(window, "_lastParameterReadAt", -3001L);
        before = serial.Sent.Count;
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Program.Check(session.IsBusy && serial.Sent.Count == before, "queued RX still holds query until UI response processing");
        Pump();
        Program.Check(!((OrdinaryQueryTracker)Get(window, "_ordinaryQueries")!).IsBusy &&
            ((TextBox)window.FindName("tbx_Seq1_Current")).Text == "7" && !session.Verified,
            "RX queued before write drains matching query without overwriting edits or verifying new write");
        session.Tick();
        Program.Check(session.IsBusy && serial.Sent.Count == before + 1 && serial.Sent[^1][3] == 4,
            "queued matching config response releases draining write without false timeout");
        Receive(0x82, new byte[] { 2 });
        ((TextBox)window.FindName("tbx_Seq1_Current")).Text = "5";
        var queries = new OrdinaryQueryTracker(() => now);
        Set(window, "_ordinaryQueries", queries);
        Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
        Call(window, "SendReadConfigCommand", (byte)2, (byte)5, (byte)1, (byte)0);
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs()); before = serial.Sent.Count;
        now += 3000; Call(window, "TickOrdinaryQueries"); session.Tick();
        Program.Check(!session.IsBusy && serial.Sent.Count == before && status.Text.Contains("尚未发送"),
            "query timeout cancels queued write instead of releasing it onto unknown response");
        defaults[4] = 10;
        Receive(0x8A, defaults);
        Program.Check(((TextBox)window.FindName("tbx_Seq1_Current")).Text == "5", "unmatched late config cannot overwrite edits");
        serial.OnSend = null;
        Call(window, "ResetFirmwareMainSession");
        Set(window, "_ordinaryQueries", new OrdinaryQueryTracker());
        Set(window, "_parameterWrite", new ParameterWriteSession(f => (bool)Call(window, "SendFrame", f)!, () => true));
        serial.SendBlocked = f => ((StandbyPeriodSession)Get(window, "_standbyPeriod")!).Blocks(f) ||
            ((CurrentCalibrationSession)Get(window, "_currentCalibration")!).Blocks(f) ||
            ((CurrentCalibrationSession)Get(window, "_feedbackCalibration")!).Blocks(f) ||
            ((ParameterWriteSession)Get(window, "_parameterWrite")!).Blocks(f) ||
            ((OrdinaryQueryTracker)Get(window, "_ordinaryQueries")!).Blocks(f);
    }

    private static void CheckPressureFields(MainWindow window, MainViewModel vm, FakeSerial serial)
    {
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        var tabs = (TabControl)window.FindName("MainTabControl");
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => t.Header?.ToString() == "FCU参数配置");
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(1280, 780)); root.Arrange(new Rect(0, 0, 1280, 780)); root.UpdateLayout();
        var red = (TextBox)window.FindName("tbx_HighPressureRed");
        var yellow = (TextBox)window.FindName("tbx_HighPressureYellow");
        var write = (Button)window.FindName("btn_WritePressureParams");
        var status = (TextBlock)window.FindName("tbk_ParameterWriteStatus");
        var session = (ParameterWriteSession)Get(window, "_parameterWrite")!;
        Set(window, "_isSerialOpen", true); vm.IsConnected = true;
        Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
        Set(window, "_pressureParamsLoadedFromDevice", true);
        red.Text = "250"; yellow.Text = "500"; vm.HighPressureRange = "300";
        Pump();
        int before = serial.Sent.Count;
        write.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Program.Check(red.Visibility == Visibility.Visible && yellow.Visibility == Visibility.Visible && vm.HighPressureRed == "250" && vm.HighPressureYellow == "500",
            "pressure red/yellow always visible and bound on parameter page");
        Program.Check(serial.Sent.Count == before && !session.IsBusy && status.Text.Contains("黄警值") && status.Text.Contains("量程"),
            "range below visible threshold rejects whole pressure write with persistent field error");
        red.Text = "100"; yellow.Text = "200"; vm.HighPressureMin = "50"; vm.HighPressureMax = "300"; Pump();
        write.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump();
        Program.Check(session.IsBusy && !red.IsEnabled && !yellow.IsEnabled &&
            serial.Sent[^1][5..23].SequenceEqual(Convert.FromHexString("01010032006400C8012C00140064012C00FA")),
            "visible pressure inputs build full eight-field big-endian write and freeze during confirmation");
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x82, new byte[] { 0 })); Pump();
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x8A,
            Convert.FromHexString("0101000032006400C8012C00140064012C00FA"))); Pump();
        Program.Check(session.Verified && red.IsEnabled && yellow.IsEnabled && status.Text.Contains("回读一致"),
            "actual pressure button verifies all visible thresholds and range after ACK");
        vm.HighPressureMin = "100"; red.Text = "250"; yellow.Text = "500"; vm.HighPressureMax = "5000"; vm.HighPressureRange = "5000";
        Call(window, "ResetFirmwareMainSession");
    }

    private static void CheckPollingTimeoutHealth(MainWindow window, MainViewModel vm, FakeSerial serial)
    {
        Set(window, "_isSerialOpen", true); vm.IsConnected = true; vm.DeviceAddress = "2";
        var polling = (DispatcherTimer)Get(window, "_pollingTimer")!;
        var savedInterval = polling.Interval;
        foreach (int interval in new[] { 1000, 5000 })
        {
            Call(window, "ResetFirmwareMainSession");
            Set(window, "_awaitingStackInfo", false); Set(window, "_diagDoneForConnection", false);
            long now = 10000;
            Set(window, "_ordinaryQueries", new OrdinaryQueryTracker(() => now));
            serial.OnSend = f => Call(window, "OnFrameSent", f);
            polling.Interval = TimeSpan.FromMilliseconds(interval);
            Call(window, "PollingTimer_Tick", window, EventArgs.Empty);
            for (int i = 0; i < 5; i++)
            {
                // 驱动250ms超时清理后，再驱动较慢的轮询tick；不等真实设备或真实秒数。
                now += 3000; Call(window, "TickOrdinaryQueries");
                Program.Check(!(bool)Get(window, "_awaitingStackInfo")!, $"{interval}ms poll releases expired serial wait");
                Call(window, "PollingTimer_Tick", window, EventArgs.Empty);
            }
            Program.Check((bool)Get(window, "_diagDoneForConnection")! && serial.Sent[^1][2] == 0,
                $"{interval}ms polling retains missing-response diagnosis across query expiry");
            Call(window, "StopStackInfoLinkDiagnosis"); Set(window, "_diagProbePending", false);
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x87, new byte[26]));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Program.Check(!(bool)Get(window, "_stackInfoResponseMissing")! && (int)Get(window, "_stackInfoMissCount")! == 0,
                $"{interval}ms poll valid target response clears missing-response health");
            Call(window, "btn_StopPolling_Click", window, new RoutedEventArgs());
            Program.Check(!(bool)Get(window, "_stackInfoResponseMissing")!, "stop polling clears missing-response health");
        }
        Set(window, "_awaitingStackInfo", true); Set(window, "_stackInfoResponseMissing", true);
        Set(window, "_diagDoneForConnection", true); Set(window, "_diagProbePending", true);
        vm.DeviceAddress = "3";
        Program.Check(!(bool)Get(window, "_awaitingStackInfo")! && !(bool)Get(window, "_stackInfoResponseMissing")! &&
            !(bool)Get(window, "_diagDoneForConnection")! && !(bool)Get(window, "_diagProbePending")!,
            "target change clears serial wait and polling diagnosis lifecycle together");
        vm.DeviceAddress = "2";
        polling.Interval = savedInterval;
        Call(window, "ResetFirmwareMainSession");
        serial.OnSend = null;
        Set(window, "_ordinaryQueries", new OrdinaryQueryTracker());
    }

    private static void CheckProbeRecovery(MainWindow window, MainViewModel vm, FakeSerial serial)
    {
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        Set(window, "_isSerialOpen", true); vm.IsConnected = true; vm.DeviceAddress = "2";
        Call(window, "ResetFirmwareMainSession");
        Set(window, "_lastSharedSetAt", -3001L); Set(window, "_lastParameterReadAt", -3001L);
        long now = 10000;
        var queries = new OrdinaryQueryTracker(() => now);
        Set(window, "_ordinaryQueries", queries);
        var session = new ParameterWriteSession(f => (bool)Call(window, "SendFrame", f)!,
            () => (bool)Call(window, "CanSendParameterWrite")!, () => now);
        Set(window, "_parameterWrite", session);
        serial.OnSend = f => Call(window, "OnFrameSent", f);
        Call(window, "StartStackInfoLinkDiagnosis", (byte)2);
        var timer = (DispatcherTimer)Get(window, "_diagProbeTimer")!;
        Program.Check(timer.Interval.TotalMilliseconds == 600 && (bool)Get(window, "_diagProbePending")! && queries.IsBusy,
            "diagnosis starts actual 600ms timer and tracks broadcast query");
        System.Threading.Thread.Sleep(650); Pump();
        Program.Check(!(bool)Get(window, "_diagProbePending")! && Get(window, "_diagProbeTimer") == null && queries.IsBusy,
            "actual probe timeout releases diagnosis gate but preserves unanswered query isolation");
        int before = serial.Sent.Count;
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Program.Check(session.IsBusy && serial.Sent.Count == before, "post-probe write waits for old broadcast query");
        now += 3000; Call(window, "TickOrdinaryQueries");
        Program.Check(!session.IsBusy && serial.Sent.Count == before, "unanswered broadcast query cancels queued write without sending");
        now += 3000;
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x87, new byte[26])); Pump();
        Call(window, "btn_SetLoadSequenceParams_Click", window, new RoutedEventArgs());
        Program.Check(session.IsBusy && serial.Sent[^1][3] == 4, "recovered target can write after probe timeout and quiet window");
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x82, new byte[] { 2 })); Pump();
        Call(window, "StartStackInfoLinkDiagnosis", (byte)2);
        Set(window, "_stackInfoResponseMissing", true);
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(0, 0x87, new byte[26])); Pump();
        Program.Check((bool)Get(window, "_stackInfoResponseMissing")!, "broadcast answer never clears configured-target health");
        timer = (DispatcherTimer)Get(window, "_diagProbeTimer")!;
        timer.Interval = TimeSpan.FromMilliseconds(1); System.Threading.Thread.Sleep(30); Pump();
        Program.Check(vm.StatusMessage.Contains("疑似设备地址不匹配") && !(bool)Get(window, "_diagProbePending")!,
            "answered probe result survives terminal pending cleanup");
        Call(window, "StartStackInfoLinkDiagnosis", (byte)2);
        Call(window, "btn_StopPolling_Click", window, new RoutedEventArgs());
        Program.Check(!(bool)Get(window, "_diagProbePending")! && Get(window, "_diagProbeTimer") == null,
            "stop polling cancels diagnosis timer and gate");
        Call(window, "StartStackInfoLinkDiagnosis", (byte)2);
        Call(window, "btn_StartPolling_Click", window, new RoutedEventArgs());
        Program.Check(!(bool)Get(window, "_diagProbePending")! && Get(window, "_diagProbeTimer") == null,
            "restart polling cancels prior diagnosis timer and gate");
        Call(window, "btn_StopPolling_Click", window, new RoutedEventArgs());
        Call(window, "ResetFirmwareMainSession");
        serial.OnSend = null;
        Set(window, "_ordinaryQueries", new OrdinaryQueryTracker());
        Set(window, "_parameterWrite", new ParameterWriteSession(f => (bool)Call(window, "SendFrame", f)!, () => true));
    }

    private static void CheckMonitoring(MainWindow window, MainViewModel vm)
    {
        void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void Receive(byte function, byte[] data, byte address = 2)
        {
            Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(address, function, data));
            Pump();
        }
        Set(window, "_isSerialOpen", true);
        vm.DeviceAddress = "2";
        Call(window, "ResetMonitoring");
        byte[] stack = new byte[26];
        stack[0] = 2; stack[1] = 0x0D; stack[2] = 0xA6; stack[4] = 69;
        stack[8] = 118; stack[10] = 19;
        Receive(0x87, stack);
        Program.Check(vm.HighPressure == "3494" && vm.LowPressure == "69" && vm.DCDCInputCurrent == (1.9).ToString("F1"),
            "valid telemetry retains firmware pressure and current scaling");
        Set(window, "_awaitingStackInfo", true);
        Receive(0x87, Array.Empty<byte>());
        Program.Check(vm.HighPressure == "3494" && vm.DCDCInputCurrent == (1.9).ToString("F1") &&
            (bool)Get(window, "_awaitingStackInfo")! && ((TextBlock)window.FindName("tbk_StackDataStatus")).Text.Contains("无效"),
            "malformed87 preserves last data and cannot acknowledge polling");
        byte[] damaged = ProtocolHandler.BuildRequestFrame(2, 0x87, stack); damaged[^1] ^= 1;
        Call(window, "OnFrameReceived", damaged); Pump();
        Program.Check(vm.HighPressure == "3494", "invalid87 CRC never updates readings");
        Receive(0x87, new byte[26], 3);
        Program.Check(vm.HighPressure == "3494", "another device cannot overwrite telemetry");
        Receive(0x87, new byte[26], 0);
        Program.Check(vm.HighPressure == "3494", "broadcast probe cannot overwrite configured target telemetry");
        Receive(0x87, new byte[26]);
        Program.Check(vm.HighPressure == "0" && vm.DCDCInputCurrent == (0.0).ToString("F1"), "real zero telemetry remains valid");
        byte[] load = new byte[14]; load[2] = 19; load[3] = 1; load[4] = 0x7C; load[8] = 233;
        Receive(0xF2, load);
        Receive(0xF2, Array.Empty<byte>());
        Program.Check(((TextBlock)window.FindName("tbk_LoadCurrentPower")).Text == (23.3).ToString("F1") &&
            ((TextBlock)window.FindName("tbk_LoadTargetCurrent")).Text == (38.0).ToString("F1") &&
            ((Label)window.FindName("lbl_LoadPeakCurrent")).Content.ToString()!.Contains("扫描峰值"),
            "load values stay unmodified on malformed F2 and peak has correct label");
        Set(window, "_lastStackInfoAt", Environment.TickCount64 - 20000);
        Call(window, "RenderMonitoringStatus");
        Program.Check(((TextBlock)window.FindName("tbk_StackDataStatus")).Text.Contains("过期") && vm.HighPressure == "0",
            "stale data explicitly labelled without inventing replacement values");
        var timer = (DispatcherTimer)Get(window, "_pollingTimer")!;
        timer.Interval = TimeSpan.FromMilliseconds(500);
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x87, stack));
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0xF2, load));
        System.Threading.Thread.Sleep(3100); // 模拟 UI 忙，已经收到的报文仍排在 Dispatcher 队列。
        Pump();
        Call(window, "RenderMonitoringStatus"); // 明确刷新年龄，不依赖250ms定时器与队列的先后顺序。
        Program.Check(((TextBlock)window.FindName("tbk_StackDataStatus")).Text.Contains("过期") &&
            ((TextBlock)window.FindName("tbk_LoadDataStatus")).Text.Contains("过期"),
            "Dispatcher backlog cannot turn old RX packets into fresh readings");
        vm.DeviceAddress = "0";
        Receive(0x87, stack, 0);
        Program.Check(vm.HighPressure == "3494", "configured broadcast target retains original monitoring support");
        vm.DeviceAddress = "2";
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x87, stack));
        Call(window, "ResetFirmwareMainSession"); Pump();
        Program.Check(vm.HighPressure == "--" && ((TextBlock)window.FindName("tbk_LoadCurrentPower")).Text == "--",
            "queued previous-session telemetry cannot refill cleared target");
        Set(window, "_isSerialOpen", false);
    }

    private static void RenderPages(MainWindow window, string directory)
    {
        Directory.CreateDirectory(directory);
        var tabs = (TabControl)window.FindName("MainTabControl");
        var root = (FrameworkElement)window.Content;
        Set(window, "_isSerialOpen", true);
        ((CheckBox)window.FindName("chk_DirectBmsMode")).IsChecked = false;
        var cache = (BmsCacheSession)Get(window, "_bmsCache")!;
        cache.Request(2);
        cache.Receive(ProtocolHandler.BuildRequestFrame(2, 0x91,
            Convert.FromHexString("033CFB2E1194000000000000030000000000")));
        Call(window, "RenderBmsCache");
        void Select(string header)
        {
            tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => t.Header?.ToString() == header);
            root.Measure(new Size(1280, 780)); root.Arrange(new Rect(0, 0, 1280, 780)); root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            root.UpdateLayout();
        }
        void Save(FrameworkElement element, string name)
        {
            int width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth));
            int height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var drawing = background.RenderOpen()) drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            bitmap.Render(background);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(directory, name)); encoder.Save(output);
        }
        void ScrollTo(FrameworkElement element, bool top = false)
        {
            DependencyObject? parent = element;
            while (parent != null && parent is not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
            if (parent is ScrollViewer viewer && viewer.Content is Visual content)
            {
                viewer.ScrollToVerticalOffset(top ? 0 : Math.Max(0, element.TransformToAncestor(content).Transform(new Point()).Y - 35));
                root.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                root.UpdateLayout();
            }
        }
        ((MainViewModel)window.DataContext).IsConnected = true;
        ((ParameterWriteSession)Get(window, "_parameterWrite")!).ReportRejection("电流时序回读不一致，未确认保存；请检查设备后重试");
        Call(window, "RenderParameterWrite");
        Select("FCU参数配置"); ScrollTo((FrameworkElement)window.FindName("grp_PressureParameters"), true);
        Save(root, "压力整组与写入结果-离线验收.png");
        Select("BMS电池管理"); Save(root, "BMS缓存-离线验收.png");
        Select("电流设置");
        root.UpdateLayout();
        // 仅选中 1.5mΩ 而未点「应用」：串口设置区的说明应提示尚未生效。
        var shuntCombo = (ComboBox)window.FindName("cbx_InputShuntMode");
        shuntCombo.SelectedIndex = 1; root.UpdateLayout();
        Save(root, "输入采样电阻规格-未应用提醒-离线验收.png");
        shuntCombo.SelectedIndex = 0; root.UpdateLayout();
        Save(root, "输入采样电阻规格-离线验收.png");
        // 仅呈现 1.5mΩ 时的界面状态：直接改运行值并刷新显示，不触发切换流程（清空、重读、保存）。
        ProtocolConstants.TrySetInputShunt(ProtocolConstants.InputShuntMode.Shunt1p5mOhm);
        Call(window, "RenderInputShuntMode");
        byte[] shuntSample = new byte[26]; shuntSample[9] = 0x01; shuntSample[10] = 0x2C; // 线上 30.0A
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x87, shuntSample));
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        root.UpdateLayout();
        Save(root, "输入采样电阻规格1.5mΩ-离线验收.png"); // 应显示实际 40.0A
        Select("系统监控");
        ScrollTo((FrameworkElement)window.FindName("tbk_StackDataStatus"), true);
        Save(root, "系统监控数据状态1.5mΩ-离线验收.png"); // 口径提示为橙色，DCDC 输入电流显示实际 40.0A
        ProtocolConstants.TrySetInputShunt(ProtocolConstants.InputShuntMode.Shunt2mOhm);
        Call(window, "RenderInputShuntMode"); root.UpdateLayout();
        Select("电流设置");
        ((CurrentCalibrationSession)Get(window, "_currentCalibration")!).Reset();
        ((CurrentCalibrationSession)Get(window, "_feedbackCalibration")!).Reset();
        Call(window, "RenderCalibrations");
        ((MainViewModel)window.DataContext).IsConnected = true;
        byte[] stackSample = new byte[26];
        stackSample[0] = 2; stackSample[1] = 0x0D; stackSample[2] = 0xA6; stackSample[4] = 69;
        stackSample[5] = 1; stackSample[8] = 118; stackSample[10] = 57;
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0x87, stackSample));
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        void ScrollToGroup(FrameworkElement group)
        {
            DependencyObject? scroll = group;
            while (scroll != null && scroll is not ScrollViewer) scroll = VisualTreeHelper.GetParent(scroll);
            if (scroll is ScrollViewer viewer && viewer.Content is Visual content)
            {
                viewer.ScrollToVerticalOffset(Math.Max(0, group.TransformToAncestor(content).Transform(new Point(0, 0)).Y - 35));
                root.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                root.UpdateLayout();
            }
        }
        ScrollToGroup((FrameworkElement)window.FindName("grp_CurrentCalibration"));
        Save(root, "输入拉载标定0302-离线验收.png");
        ScrollToGroup((FrameworkElement)window.FindName("grp_FeedbackCalibration"));
        Save(root, "输入反馈电流标定0303-离线验收.png");
        // 整组单独呈现：1280×780视口放不下整组，状态行与说明在折叠线以下。
        // 滚动容器内的子元素带视觉偏移，直接Render会得到空白，须经VisualBrush绘制。
        var fitGroup = (FrameworkElement)window.FindName("grp_FeedbackCalibration");
        fitGroup.UpdateLayout();
        int groupWidth = Math.Max(1, (int)Math.Ceiling(fitGroup.ActualWidth));
        int groupHeight = Math.Max(1, (int)Math.Ceiling(fitGroup.ActualHeight));
        var groupBitmap = new RenderTargetBitmap(groupWidth, groupHeight, 96, 96, PixelFormats.Pbgra32);
        var groupVisual = new DrawingVisual();
        using (var groupDrawing = groupVisual.RenderOpen())
        {
            groupDrawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, groupWidth, groupHeight));
            groupDrawing.DrawRectangle(new VisualBrush(fitGroup), null, new Rect(0, 0, groupWidth, groupHeight));
        }
        groupBitmap.Render(groupVisual);
        var groupEncoder = new PngBitmapEncoder(); groupEncoder.Frames.Add(BitmapFrame.Create(groupBitmap));
        using var groupOutput = File.Create(Path.Combine(directory, "输入反馈电流标定0303-整组-离线验收.png")); groupEncoder.Save(groupOutput);
        Call(window, "OnFrameReceived", ProtocolHandler.BuildRequestFrame(2, 0xF2,
            Convert.FromHexString("060039017C007602A202A2000001")));
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        ScrollTo((FrameworkElement)window.FindName("tbk_LoadState"));
        Save(root, "拉载峰值与数据状态-离线验收.png");
        Select("系统监控");
        ScrollTo((FrameworkElement)window.FindName("tbk_StackDataStatus"), true);
        Save(root, "系统监控数据状态-离线验收.png");
        var input = (FrameworkElement)window.FindName("tbx_StandbyPeriod");
        DependencyObject? scroll = input;
        while (scroll != null && scroll is not ScrollViewer) scroll = VisualTreeHelper.GetParent(scroll);
        if (scroll is ScrollViewer viewer)
        {
            viewer.ScrollToEnd(); root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            root.UpdateLayout();
        }
        Save(root, "待机周期-离线验收.png");
        tabs.SelectedItem = Get(window, "_firmwareUpgradeTab");
        root.UpdateLayout(); Save(root, "升级边界-离线验收.png");
        Set(window, "_isSerialOpen", false);
    }
}
