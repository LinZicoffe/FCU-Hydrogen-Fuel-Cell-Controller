using System;
using FCU_氢燃料电池控.Models;

namespace FCU_氢燃料电池控.Protocol
{
    /// <summary>
    /// 输入拉载电流在「界面实际电流」与「下位机线上数值」之间的换算。
    /// 下位机按 2mΩ 采样电阻换算（ISMON 0.25～1.25V 对应 0～50A，20mV/A）。1.5mΩ 硬件为 15mV/A
    /// （零点不变，每 5A 升 0.075V），同一线上数值对应的实际电流是 2mΩ 的 4/3，
    /// 因此 1.5mΩ 模式下发前乘 0.75、上报后乘 4/3；2mΩ 模式全部原值返回。
    /// 只用于输入拉载电流及其派生的输入功率。输出电流、电压、BMS 数据不经过本类。
    /// </summary>
    public static class InputShuntScale
    {
        /// <summary>下位机接受的电流原始值上限（0.1A），对应固件 FCU_DCDC_MAX_CURRENT_0P1A。</summary>
        public const ushort FirmwareMaxCurrent0P1A = 500;

        private static bool Is1p5mOhm => ProtocolConstants.InputShunt == ProtocolConstants.InputShuntMode.Shunt1p5mOhm;

        /// <summary>
        /// 界面可填写的最大设定电流（0.1A），即下位机原始值上限换算到界面的值：
        /// 2mΩ 为 50.0A；1.5mΩ 为 66.7A，下发后仍是线上 500。取 <see cref="FromWire0P1"/> 的结果而不是截断值，
        /// 这样设备回读的设定值不会超出可填写的上限，可以原样写回。
        /// </summary>
        public static int MaxSetCurrent0P1A => Is1p5mOhm ? FromWire0P1(FirmwareMaxCurrent0P1A) : FirmwareMaxCurrent0P1A;

        /// <summary>界面设定电流（0.1A）转为线上数值（0.1A），四舍五入。</summary>
        public static ushort ToWire0P1A(ushort actual0P1A)
        {
            return Is1p5mOhm ? (ushort)((actual0P1A * 3 + 2) / 4) : actual0P1A;
        }

        /// <summary>
        /// 下位机上报的输入电流（0.1A）或输入功率（0.1W）转为实际值，四舍五入并封顶 6553.5。
        /// </summary>
        public static ushort FromWire0P1(ushort wire0P1)
        {
            if (!Is1p5mOhm) return wire0P1;
            return (ushort)Math.Min((wire0P1 * 4 + 1) / 3, ushort.MaxValue);
        }

        /// <summary>
        /// 界面填写的标定系数转为写给下位机的系数：k 不变，b 乘线上比例（1.5mΩ 为 0.75）。
        /// 下位机的 b 作用在上位机已缩放的线上数值上：界面目标 T 以 0.75T 下发，下位机算 (0.75T−b)/k；
        /// 要得到 0.75×(T−b界面)/k，须令 b = 0.75×b界面。
        /// </summary>
        public static CurrentCalibration ToWire(CurrentCalibration display)
        {
            if (!Is1p5mOhm) return display;
            return new CurrentCalibration(display.K, WireB(display.B));
        }

        /// <summary>
        /// 下位机回读的标定系数转为界面显示：k 不变，b 除以 0.75 后取最近的 float32。
        /// 经 <see cref="ToWire"/> 写入的 b 回读后再写回仍是同一个线上值。下位机里原有的其他 b
        /// （例如 2mΩ 时写入的）约有 1/6 的取值没有能精确写回的界面值，原样再写最多相差 1 个 float32
        /// 最低位（相对约 6e-8），对标定效果没有影响。
        /// </summary>
        public static CurrentCalibration FromWire(CurrentCalibration wire)
        {
            if (!Is1p5mOhm) return wire;
            double displayB = wire.B / 0.75;
            float b = displayB > float.MaxValue ? float.MaxValue : displayB < float.MinValue ? float.MinValue : (float)displayB;
            return new CurrentCalibration(wire.K, b);
        }

        private static float WireB(float displayB) => (float)(displayB * 0.75);

        /// <summary>规格的显示名。</summary>
        public static string NameOf(ProtocolConstants.InputShuntMode mode) =>
            mode == ProtocolConstants.InputShuntMode.Shunt1p5mOhm ? "1.5mΩ" : "2mΩ";

        /// <summary>当前规格的显示名。</summary>
        public static string DisplayName => NameOf(ProtocolConstants.InputShunt);
    }
}
