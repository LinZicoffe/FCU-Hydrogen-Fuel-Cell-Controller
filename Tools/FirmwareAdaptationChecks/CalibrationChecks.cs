using FCU_氢燃料电池控.Models;
using FCU_氢燃料电池控.Protocol;
using FCU_氢燃料电池控.Services;

internal static class CalibrationChecks
{
    public static void Run()
    {
        byte[] H(string s) => Convert.FromHexString(s);
        var defaults = new CurrentCalibration(1, 0);
        var example = new CurrentCalibration(.945833f, -.788056f);
        var fitted = new CurrentCalibration(.9712f, -.2675f);
        var load = CurrentCalibrationDefinition.Load;
        var feedback = CurrentCalibrationDefinition.Feedback;
        byte[] Reply(CurrentCalibration c, CurrentCalibrationDefinition d) => ProtocolHandler.BuildRequestFrame(1, 0x8A,
            new[] { d.IdHigh, d.IdLow, (byte)0 }.Concat(CurrentCalibrationProtocol.Write(1, c, d)[7..15]).ToArray());
        byte[] Ack(byte result, byte address = 1) => ProtocolHandler.BuildRequestFrame(address, 0x82, new[] { result });
        Program.Check(CurrentCalibrationProtocol.Write(1, defaults).SequenceEqual(H("AA5501050A03023F800000000000008C65")), "0302 documented default frame");
        Program.Check(CurrentCalibrationProtocol.Write(1, example).SequenceEqual(H("AA5501050A03023F72221DBF49BE0A623D")), "0302 documented negative-b frame");
        Program.Check(CurrentCalibrationProtocol.Read(1).SequenceEqual(H("AA55010A03030200127B")), "0302 documented read frame");
        byte[] back = H("AA55018A0B0302003F80000000000000E7B3");
        Program.Check(CurrentCalibrationProtocol.TryParse(back, 1, out var c) && c == defaults, "0302 documented readback");
        Program.Check(ResponseParser.TryValidateReadConfigResponse(back, 0x0302, out _), "0302 length registry");
        Program.Check(CurrentCalibrationProtocol.TryParse(Reply(example, load), 1, out c) && c == example, "0302 negative offset roundtrip");
        Program.Check(!CurrentCalibrationProtocol.TryParse(back, 2, out _), "0302 wrong address rejected");
        var bad = back.ToArray(); bad[^1] ^= 1;
        Program.Check(!CurrentCalibrationProtocol.TryParse(bad, 1, out _), "0302 corrupted CRC rejected");
        foreach (var data in new[] { new byte[] { 3, 2, 0 }, new byte[10], new byte[] { 3, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0 },
            new byte[] { 3, 2, 1, 63, 128, 0, 0, 0, 0, 0, 0 } })
            Program.Check(!CurrentCalibrationProtocol.TryParse(ProtocolHandler.BuildRequestFrame(1, 0x8A, data), 1, out _), "0302 wrong length/id/subindex rejected");
        foreach (var invalid in new[] { new CurrentCalibration(0, 0), new CurrentCalibration(-1, 0), new CurrentCalibration(float.NaN, 0),
            new CurrentCalibration(float.PositiveInfinity, 0), new CurrentCalibration(1, float.NaN), new CurrentCalibration(1, float.NegativeInfinity) })
        {
            bool threw = false; try { CurrentCalibrationProtocol.Write(1, invalid); } catch (ArgumentOutOfRangeException) { threw = true; }
            Program.Check(threw, "0302 invalid float rejected before send");
        }
        foreach (var edge in new[] { new CurrentCalibration(float.Epsilon, float.MinValue), new CurrentCalibration(float.MaxValue, float.MaxValue) })
            Program.Check(CurrentCalibrationProtocol.TryParse(Reply(edge, load), 1, out c) && c == edge, "0302 finite float32 boundaries allowed");
        // 独立固定旧0301帧，不与0302参数体拼接。
        Program.Check(ProtocolHandler.BuildRequestFrame(1, 5, H("030100500014")).Length == 13 &&
            ResponseParser.TryValidateReadConfigResponse(ProtocolHandler.BuildRequestFrame(1, 0x8A, H("03010000500014")), 0x0301, out _), "0301 layout preserved");
        var parser = new ProtocolHandler(); int frames = 0;
        parser.FrameReceived += f => { if (CurrentCalibrationProtocol.TryParse(f, 1, out _)) frames++; };
        foreach (byte b in back[..8]) parser.ProcessReceivedByte(b);
        Program.Check(frames == 0, "0302 fragmented response waits");
        foreach (byte b in back[8..]) parser.ProcessReceivedByte(b);
        Program.Check(frames == 1, "0302 fragmented response completes");

        // 0x0303：450V_FCU_NewPCB main@915171f文档示例，CRC与float32已用独立实现核对。
        byte[] back3 = H("AA55018A0B0303003F8000000000000088F6");
        Program.Check(ProtocolConstants.PARAM_TYPE_IN_CURRENT_CALIBRATION == 0x0303 && feedback.IdHigh == 3 && feedback.IdLow == 3, "0303 definition follows protocol constant");
        Program.Check(CurrentCalibrationProtocol.Write(1, defaults, feedback).SequenceEqual(H("AA5501050A03033F800000000000006746")), "0303 documented default frame");
        Program.Check(CurrentCalibrationProtocol.Write(1, fitted, feedback).SequenceEqual(H("AA5501050A03033F78A090BE88F5C3D8BA")), "0303 documented fitted frame");
        Program.Check(CurrentCalibrationProtocol.Read(1, feedback).SequenceEqual(H("AA55010A03030300214A")), "0303 documented read frame");
        Program.Check(CurrentCalibrationProtocol.TryParse(back3, 1, out var c3, feedback) && c3 == defaults, "0303 documented readback");
        Program.Check(CurrentCalibrationProtocol.TryParse(H("AA55018A0B0303003F78A090BE88F5C3370A"), 1, out c3, feedback) && c3 == fitted, "0303 documented fitted readback");
        Program.Check(ResponseParser.TryValidateReadConfigResponse(back3, 0x0303, out _), "0303 length registry");
        Program.Check(Ack(0).SequenceEqual(H("AA55018201004FE0")), "0303 documented ACK frame");
        byte[] same = CurrentCalibrationProtocol.Write(1, fitted, feedback), set = CurrentCalibrationProtocol.Write(1, fitted);
        Program.Check(same.Length == 17 && same[4] == 10 && set[4] == 10 && !same[5..7].SequenceEqual(set[5..7]) &&
            same[..5].SequenceEqual(set[..5]) && same[7..15].SequenceEqual(set[7..15]) && !same[15..].SequenceEqual(set[15..]), "0303 write differs from 0302 only in the parameter id and CRC");
        // 两组回读不可互认：ID不同即拒绝，缺省定义仍是0x0302。
        Program.Check(!CurrentCalibrationProtocol.TryParse(back, 1, out _, feedback) && !CurrentCalibrationProtocol.TryParse(back3, 1, out _) &&
            !CurrentCalibrationProtocol.TryParse(back3, 2, out _, feedback), "0302/0303 readbacks are not interchangeable");
        var bad3 = back3.ToArray(); bad3[^1] ^= 1;
        Program.Check(!CurrentCalibrationProtocol.TryParse(bad3, 1, out _, feedback), "0303 corrupted CRC rejected");
        foreach (var data in new[] { new byte[] { 3, 3, 0 }, new byte[10], new byte[] { 3, 2, 0, 63, 128, 0, 0, 0, 0, 0, 0 },
            new byte[] { 3, 3, 1, 63, 128, 0, 0, 0, 0, 0, 0 }, new byte[] { 3, 3, 0, 127, 192, 0, 0, 0, 0, 0, 0 },
            new byte[] { 3, 3, 0, 63, 128, 0, 0, 0, 128, 128, 0, 0 } })
            Program.Check(!CurrentCalibrationProtocol.TryParse(ProtocolHandler.BuildRequestFrame(1, 0x8A, data), 1, out _, feedback), "0303 wrong length/id/subindex/nonfinite rejected");
        foreach (var invalid in new[] { new CurrentCalibration(0, 0), new CurrentCalibration(-1, 0), new CurrentCalibration(float.NaN, 0),
            new CurrentCalibration(float.PositiveInfinity, 0), new CurrentCalibration(1, float.NaN), new CurrentCalibration(1, float.NegativeInfinity) })
        {
            bool threw = false; try { CurrentCalibrationProtocol.Write(1, invalid, feedback); } catch (ArgumentOutOfRangeException) { threw = true; }
            Program.Check(threw, "0303 invalid float rejected before send");
        }
        foreach (var edge in new[] { new CurrentCalibration(float.Epsilon, float.MinValue), new CurrentCalibration(float.MaxValue, float.MaxValue) })
            Program.Check(CurrentCalibrationProtocol.TryParse(Reply(edge, feedback), 1, out c3, feedback) && c3 == edge, "0303 finite float32 boundaries allowed");
        var parser3 = new ProtocolHandler(); int frames3 = 0;
        parser3.FrameReceived += f => { if (CurrentCalibrationProtocol.TryParse(f, 1, out _, feedback)) frames3++; };
        foreach (byte b in back3[..9]) parser3.ProcessReceivedByte(b);
        Program.Check(frames3 == 0, "0303 fragmented response waits");
        foreach (byte b in back3[9..]) parser3.ProcessReceivedByte(b);
        Program.Check(frames3 == 1, "0303 fragmented response completes");

        SessionChecks(load, example, back, "0302");
        SessionChecks(feedback, fitted, back3, "0303");

        // 会话层隔离：忙会话只认本组ID的回读，另一组的回读或空应答不能推进本组。
        var cross = new CurrentCalibrationSession(_ => true, () => 0, feedback);
        cross.Write(1, fitted);
        Program.Check(!cross.Receive(Reply(example, load)) && cross.IsBusy && cross.Actual == null, "0303 session ignores 0302 readback while writing");
        cross.Receive(Ack(0));
        Program.Check(!cross.Receive(back) && cross.IsBusy && !cross.Verified && cross.Actual == null, "0303 session does not verify against 0302 readback");
        Program.Check(cross.Receive(Reply(fitted, feedback)) && cross.Verified, "0303 session verifies only its own readback");
        var crossLoad = new CurrentCalibrationSession(_ => true, () => 0);
        crossLoad.Read(1);
        Program.Check(!crossLoad.Receive(back3) && crossLoad.IsBusy && crossLoad.Actual == null, "0302 session ignores 0303 readback");
        crossLoad.Receive(ProtocolHandler.BuildRequestFrame(1, 0x8A, new byte[] { 3, 3, 0 }));
        Program.Check(crossLoad.IsBusy && !crossLoad.Status.Contains("不支持"), "0302 session does not treat foreign empty response as unsupported");
    }

    // 两组标定共用同一会话实现；用各自的文档回读帧跑同一套异常路径，避免只覆盖0x0302。
    private static void SessionChecks(CurrentCalibrationDefinition definition, CurrentCalibration example, byte[] back, string label)
    {
        byte[] Reply(CurrentCalibration c) => ProtocolHandler.BuildRequestFrame(1, 0x8A,
            new[] { definition.IdHigh, definition.IdLow, (byte)0 }.Concat(CurrentCalibrationProtocol.Write(1, c, definition)[7..15]).ToArray());
        byte[] Ack(byte result, byte address = 1) => ProtocolHandler.BuildRequestFrame(address, 0x82, new[] { result });
        var defaults = new CurrentCalibration(1, 0);
        byte[] Read() => CurrentCalibrationProtocol.Read(1, definition);

        long now = 0; var sent = new List<byte[]>(); CurrentCalibrationSession session = null!;
        session = new CurrentCalibrationSession(f => { Program.Check(!session.Blocks(f), label + " own lease frame allowed"); sent.Add(f); return true; }, () => now, definition);
        Program.Check(session.Name == definition.Name && session.Status.Contains(definition.Name), label + " status names its own calibration");
        Program.Check(session.Write(1, example) && session.IsBusy && !session.Read(1), label + " one pending transaction");
        Program.Check(session.Blocks(Read()) && session.Blocks(FirmwareMainProtocol.WriteStandbyPeriod(1, 60)), label + " blocks other shared writes/reads");
        Program.Check(!session.Blocks(ProtocolHandler.BuildRequestFrame(1, 9, Array.Empty<byte>())) &&
            !session.Blocks(ProtocolHandler.BuildRequestFrame(1, 0x0D, new byte[] { 1 })), label + " safety stop and return allowed");
        Program.Check(!session.Receive(Ack(0, 2)) && session.IsBusy, label + " wrong-address ACK ignored");
        Program.Check(session.Receive(Ack(0)) && session.IsBusy && !session.Verified && sent[^1].SequenceEqual(Read()), label + " ACK initiates readback");
        Program.Check(session.Receive(Reply(example)) && session.Verified && session.Actual == example && !session.IsBusy, label + " matching float32 verified");
        session.Write(1, example); session.Receive(Ack(0)); session.Receive(back);
        Program.Check(!session.Verified && session.Status.Contains("不一致") && session.Actual == defaults, label + " mismatch not success");
        foreach (byte error in new byte[] { 2, 3, 5, 9 })
        {
            session.Write(1, example); int before = sent.Count; session.Receive(Ack(error));
            Program.Check(!session.IsBusy && !session.Verified && session.Status.Contains("失败") && sent.Count == before, label + " error without blind retry");
        }
        session.Read(1); session.Receive(ProtocolHandler.BuildRequestFrame(1, 0x8A, new byte[] { definition.IdHigh, definition.IdLow, 0 }));
        Program.Check(session.Status.Contains("不支持") && session.Status.Contains(definition.Name) && session.Actual == null && !session.IsBusy, label + " old firmware empty response");
        session.Read(1); var invalidData = new byte[] { definition.IdHigh, definition.IdLow, 0, 127, 192, 0, 0, 0, 0, 0, 0 };
        session.Receive(ProtocolHandler.BuildRequestFrame(1, 0x8A, invalidData));
        Program.Check(session.Status.Contains("非法") && session.Actual == null, label + " nonfinite readback rejected");
        session.Read(1); now = ProtocolConstants.SharedResponseWindowMs - 1; session.Tick(); Program.Check(session.IsBusy, label + " before timeout");
        now++; session.Tick(); Program.Check(!session.IsBusy && session.Status.Contains("结果未知"), label + " timeout releases lease");
        Program.Check(!session.Receive(back), label + " idle late frame ignored");
        session.Read(1); int epoch = session.Epoch; session.Reset();
        Program.Check(session.Epoch != epoch && !session.IsBusy && session.Actual == null && session.Status.Contains("中断"), label + " reset invalidates session");
        session.Write(1, example); now += 3000; session.Tick();
        Program.Check(session.MayHaveLateAck && !session.Write(1, example) &&
            session.Blocks(FirmwareMainProtocol.WriteStandbyPeriod(1, 10)), label + " write timeout guards all shared82 writes");
        Program.Check(session.Read(1) && session.Receive(back) && !session.Verified, label + " diagnostic read remains available during quiet window");
        now += 3000;
        Program.Check(!session.MayHaveLateAck && session.Write(1, example), label + " write recovers when late ACK window expires");
        session.Reset();
        var failure = new CurrentCalibrationSession(_ => false, null, definition);
        Program.Check(!failure.Write(1, example) && !failure.IsBusy && !failure.Verified, label + " write send failure");
        int sends = 0; var verifyFailure = new CurrentCalibrationSession(_ => ++sends == 1, null, definition);
        verifyFailure.Write(1, example); verifyFailure.Receive(Ack(0));
        Program.Check(!verifyFailure.IsBusy && !verifyFailure.Verified && verifyFailure.Status.Contains("发送失败"), label + " readback send failure");
    }
}
