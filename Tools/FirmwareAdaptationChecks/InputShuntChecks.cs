using System.IO;
using System.Text;
using System.Text.Json;
using FCU_氢燃料电池控.Models;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.Services;

internal static class InputShuntChecks
{
    public static void Run()
    {
        var original = ProtocolConstants.InputShunt;
        string originalPath = InputShuntSettings.StoragePath;
        string directory = Path.Combine(Path.GetTempPath(), "fcu-shunt-" + Guid.NewGuid().ToString("N"));
        var two = ProtocolConstants.InputShuntMode.Shunt2mOhm;
        var oneAndHalf = ProtocolConstants.InputShuntMode.Shunt1p5mOhm;
        // 期望值一律写成具体的 float32 位型，不用被测函数自己算出来的数当期望。
        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
        try
        {
            // 2mΩ：与改动前完全一致，所有换算原值返回。
            Program.Check(original == two, "input shunt defaults to 2mOhm");
            Program.Check(!ProtocolConstants.TrySetInputShunt((ProtocolConstants.InputShuntMode)5) && ProtocolConstants.InputShunt == two,
                "undefined shunt value is rejected and keeps 2mOhm");
            Program.Check(InputShuntScale.MaxSetCurrent0P1A == 500 && InputShuntScale.ToWire0P1A(400) == 400 &&
                InputShuntScale.FromWire0P1(300) == 300 && InputShuntScale.ToWire0P1A(501) == 501,
                "2mOhm keeps set and reported values unchanged");
            var neutral = new CurrentCalibration(0.945833f, -0.788056f);
            Program.Check(ReferenceEquals(InputShuntScale.ToWire(neutral), neutral) &&
                ReferenceEquals(InputShuntScale.FromWire(neutral), neutral), "2mOhm keeps calibration coefficients unchanged");

            Program.Check(ProtocolConstants.TrySetInputShunt(oneAndHalf) && ProtocolConstants.InputShunt == oneAndHalf &&
                InputShuntScale.DisplayName == "1.5mΩ" && InputShuntScale.NameOf(oneAndHalf) == "1.5mΩ" &&
                InputShuntScale.NameOf(two) == "2mΩ", "1.5mOhm can be selected");

            // 下发：界面实际电流 → 线上数值。上限取固件上限换算到界面的值，回读的设定值不会超出可填写范围。
            Program.Check(InputShuntScale.MaxSetCurrent0P1A == 667 && InputShuntScale.FromWire0P1(500) == 667 &&
                InputShuntScale.ToWire0P1A(667) == 500 && InputShuntScale.ToWire0P1A(668) == 501,
                "1.5mOhm set limit 66.7A is the display value of the firmware limit 500");
            Program.Check(InputShuntScale.ToWire0P1A(400) == 300 && InputShuntScale.ToWire0P1A(100) == 75 &&
                InputShuntScale.ToWire0P1A(6) == 5 && InputShuntScale.ToWire0P1A(2) == 2 && InputShuntScale.ToWire0P1A(1) == 1,
                "1.5mOhm set current is multiplied by 0.75 with half-up rounding");
            bool ordered = true;
            ushort previousWire = 0;
            for (ushort actual = 1; actual <= 667; actual++)
            {
                ushort wire = InputShuntScale.ToWire0P1A(actual);
                if (wire == 0 || wire < previousWire || wire > 500) ordered = false;
                previousWire = wire;
            }
            Program.Check(ordered, "1.5mOhm set conversion stays within 1~500 and never reorders setpoints");
            bool resendable = true;
            for (ushort wire = 1; wire <= 500; wire++)
            {
                ushort shown = InputShuntScale.FromWire0P1(wire);
                if (shown > InputShuntScale.MaxSetCurrent0P1A || InputShuntScale.ToWire0P1A(shown) != wire) resendable = false;
            }
            Program.Check(resendable, "1.5mOhm every device setpoint 1~500 reads back inside the set limit and writes back unchanged");

            // 上报：线上数值 → 界面实际值。
            Program.Check(InputShuntScale.FromWire0P1(300) == 400 && InputShuntScale.FromWire0P1(75) == 100 &&
                InputShuntScale.FromWire0P1(1) == 1 && InputShuntScale.FromWire0P1(2) == 3 && InputShuntScale.FromWire0P1(5) == 7,
                "1.5mOhm reported current and power are multiplied by 4/3 with rounding");
            Program.Check(InputShuntScale.FromWire0P1(0) == 0 && InputShuntScale.FromWire0P1(65535) == ushort.MaxValue,
                "1.5mOhm reported zero stays zero and large values clamp to ushort");

            // 标定：界面按实际电流填写，下位机 b 是线上口径。
            var wireCal = InputShuntScale.ToWire(new CurrentCalibration(1f, -4f));
            Program.Check(wireCal.K == 1f && wireCal.B == -3f, "1.5mOhm calibration keeps k and scales b by 0.75");
            Program.Check(InputShuntScale.FromWire(wireCal).B == -4f, "1.5mOhm calibration readback restores b=-4");
            Program.Check(InputShuntScale.FromWire(new CurrentCalibration(0.7125f, -3f)).K == 0.7125f,
                "1.5mOhm calibration readback keeps k");
            var fittedWire = InputShuntScale.ToWire(neutral);
            Program.Check(fittedWire.K == 0.945833f && Bits(fittedWire.B) == 0xBF174E88,
                "1.5mOhm calibration writes the fitted b as an exact float32 wire value");
            var fittedShown = InputShuntScale.FromWire(new CurrentCalibration(0.945833f, -0.59104204f));
            Program.Check(Bits(fittedShown.B) == 0xBF49BE0B &&
                InputShuntScale.ToWire(fittedShown).Equals(new CurrentCalibration(0.945833f, -0.59104204f)),
                "1.5mOhm calibration readback shows the nearest float32 and writes back the same wire b");
            // 下位机原有的 b（不是经本机写入的）约有 1/6 没有能精确写回的界面值：原样再写差 1 个最低位，之后不再变。
            var oddWire = new CurrentCalibration(1f, BitConverter.Int32BitsToSingle(0x3E4EA355));
            var oddShown = InputShuntScale.FromWire(oddWire);
            var oddAgain = InputShuntScale.ToWire(oddShown);
            Program.Check(Bits(oddShown.B) == 0x3E89C239 && Bits(oddAgain.B) == 0x3E4EA356 &&
                InputShuntScale.ToWire(InputShuntScale.FromWire(oddAgain)).Equals(oddAgain),
                "1.5mOhm calibration keeps a foreign wire b within one float32 step");
            bool stable = true;
            for (int i = -4000; i <= 4000; i++)
            {
                var once = InputShuntScale.ToWire(new CurrentCalibration(0.9f, (float)(i * 0.05)));
                if (!InputShuntScale.ToWire(InputShuntScale.FromWire(once)).Equals(once)) stable = false;
            }
            Program.Check(stable, "1.5mOhm calibration roundtrip is stable for every typed b from -200A to 200A");
            var clamped = InputShuntScale.FromWire(new CurrentCalibration(1f, float.MaxValue));
            Program.Check(clamped.K == 1f && float.IsFinite(clamped.B),
                "1.5mOhm calibration display stays finite at float32 limits");

            // 解析层：读到线上数值后即折算，界面显示代码不再关心采样电阻。
            byte[] stack = new byte[26]; stack[9] = 0x01; stack[10] = 0x2C; stack[13] = 0; stack[14] = 99;
            Program.Check(ResponseParser.TryParseStackInfo(ProtocolHandler.BuildRequestFrame(2, 0x87, stack), out var stackInfo) &&
                stackInfo.DCDCInputCurrent == 400 && stackInfo.DCDCOutputCurrent == 99, "1.5mOhm stack info scales input current only");
            Program.Check(ResponseParser.TryParseStackInfo(ProtocolHandler.BuildRequestFrame(2, 0x87, new byte[26]), out var zeroStack) &&
                zeroStack.DCDCInputCurrent == 0, "1.5mOhm stack info keeps a valid zero current");
            var sequence = ResponseParser.ParseLoadSequenceParams(
                ProtocolHandler.BuildRequestFrame(2, 0x8A, new byte[] { 5, 1, 0, 0x01, 0x2C, 0x00, 0x64 }));
            Program.Check(sequence.SequenceCount == 1 && sequence.Currents[0] == 400 && sequence.Times[0] == 100,
                "1.5mOhm sequence readback scales currents only");
            var control = ResponseParser.ParseLoadControlParams(
                ProtocolHandler.BuildRequestFrame(2, 0x8A, new byte[] { 5, 2, 0, 0x01, 0x2C, 0x03, 0xE8, 1, 0x00, 0x50, 0x00, 0x05 }));
            Program.Check(control.PeakCurrent == 400 && control.LockFactor == 1000 && control.LockFlag == 1 &&
                control.MinVoltage == 80 && control.CurrentStep == 7, "1.5mOhm control readback scales peak and step only");
            byte[] status = new byte[14];
            status[1] = 0x01; status[2] = 0x2C; status[3] = 0x01; status[4] = 0x2C; status[5] = 0x00; status[6] = 0x64;
            status[7] = 0x0B; status[8] = 0xB8; status[9] = 0x0B; status[10] = 0xB8; status[11] = 0x00; status[12] = 0x96;
            Program.Check(ResponseParser.TryParseLoadStatusReport(ProtocolHandler.BuildRequestFrame(2, 0xF2, status), out var load) &&
                load.CurrentCurrent == 400 && load.TargetCurrent == 400 && load.CurrentVoltage == 100 &&
                load.CurrentPower == 4000 && load.MaxPower == 4000 && load.LockCurrent == 200,
                "1.5mOhm load status scales input current and power, not voltage");

            Program.Check(ProtocolConstants.TrySetInputShunt(two) &&
                ResponseParser.TryParseStackInfo(ProtocolHandler.BuildRequestFrame(2, 0x87, stack), out var plainStack) &&
                plainStack.DCDCInputCurrent == 300, "2mOhm stack info stays in firmware units");

            // 本机保存：与应答窗口同一套做法。
            Directory.CreateDirectory(directory);
            InputShuntSettings.StoragePath = Path.Combine(directory, "input-shunt-mode.json");
            Program.Check(ProtocolConstants.TrySetInputShunt(oneAndHalf), "memory value before save");
            InputShuntSettings.SaveCurrent();
            Program.Check(File.ReadAllText(InputShuntSettings.StoragePath).Contains("Shunt1p5mOhm"),
                "shunt setting file records the spec name");
            ProtocolConstants.TrySetInputShunt(two);
            Program.Check(InputShuntSettings.LoadIntoProtocol(out string? error) && error == null &&
                ProtocolConstants.InputShunt == oneAndHalf, "saved shunt spec reloads");
            File.WriteAllText(InputShuntSettings.StoragePath, "{");
            Program.Check(!InputShuntSettings.LoadIntoProtocol(out error) && error != null && ProtocolConstants.InputShunt == two,
                "corrupt shunt file falls back to 2mOhm");
            File.WriteAllText(InputShuntSettings.StoragePath, JsonSerializer.Serialize(new { inputShuntMode = "9mOhm" }));
            Program.Check(!InputShuntSettings.LoadIntoProtocol(out error) && error != null && ProtocolConstants.InputShunt == two,
                "unknown shunt name falls back to 2mOhm");
            File.WriteAllText(InputShuntSettings.StoragePath, JsonSerializer.Serialize(new { inputShuntMode = "7" }));
            Program.Check(!InputShuntSettings.LoadIntoProtocol(out error) && error != null && ProtocolConstants.InputShunt == two,
                "undefined shunt number falls back to 2mOhm");
            File.Delete(InputShuntSettings.StoragePath);
            Program.Check(ProtocolConstants.TrySetInputShunt(oneAndHalf) && InputShuntSettings.LoadIntoProtocol(out error) &&
                error == null && ProtocolConstants.InputShunt == two, "missing shunt file uses 2mOhm");

            // 保存失败：目录位置被同名文件占住时以 IOException 抛出，由界面提示，内存中的规格不变。
            string blocker = Path.Combine(directory, "blocker");
            File.WriteAllText(blocker, "not a directory");
            InputShuntSettings.StoragePath = Path.Combine(blocker, "input-shunt-mode.json");
            bool saveFailed = false;
            try { InputShuntSettings.SaveCurrent(); }
            catch (IOException) { saveFailed = true; }
            Program.Check(saveFailed && ProtocolConstants.InputShunt == two,
                "shunt setting save failure surfaces as IOException and keeps the live value");

            // 读取失败：文件被别的进程独占打开时回退 2mΩ 并带回说明。
            string lockedPath = Path.Combine(directory, "locked.json");
            using (var held = new FileStream(lockedPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                held.Write(Encoding.UTF8.GetBytes("{\"inputShuntMode\":\"Shunt1p5mOhm\"}"));
                held.Flush();
                InputShuntSettings.StoragePath = lockedPath;
                ProtocolConstants.TrySetInputShunt(oneAndHalf);
                Program.Check(!InputShuntSettings.LoadIntoProtocol(out string? lockedError) && lockedError != null &&
                    ProtocolConstants.InputShunt == two, "unreadable shunt file falls back to 2mOhm");
            }

            // 非法 UTF-8 字节：读取时被替换成占位符而不抛异常，JSON 反序列化失败，同样回退 2mΩ。
            string invalidUtf8Path = Path.Combine(directory, "invalid-utf8.json");
            File.WriteAllBytes(invalidUtf8Path, new byte[] { 0x7B, 0x22, 0xC3, 0x28, 0x7D });
            InputShuntSettings.StoragePath = invalidUtf8Path;
            ProtocolConstants.TrySetInputShunt(oneAndHalf);
            Program.Check(!InputShuntSettings.LoadIntoProtocol(out string? invalidError) && invalidError != null &&
                ProtocolConstants.InputShunt == two, "invalid UTF-8 shunt file falls back to 2mOhm");
        }
        finally
        {
            ProtocolConstants.TrySetInputShunt(original);
            InputShuntSettings.StoragePath = originalPath;
            if (Directory.Exists(directory))
            {
                try { Directory.Delete(directory, true); } catch (IOException) { }
            }
        }
    }
}
