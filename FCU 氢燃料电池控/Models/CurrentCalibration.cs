using System;
using FCU_氢燃料电池控.Protocol;

namespace FCU_氢燃料电池控.Models
{
    /// <summary>0x0302：实测输入电流(A)=K×原始命令电流(A)+B，反算由固件负责；0x0303：校准后反馈电流(A)=K×原始反馈电流(A)+B。</summary>
    public sealed record CurrentCalibration(float K, float B)
    {
        public bool IsValid => float.IsFinite(K) && K > 0 && float.IsFinite(B);
    }

    /// <summary>0x0302与0x0303线上同为两个大端float32，仅参数ID、名称与生效方式不同。</summary>
    public sealed record CurrentCalibrationDefinition(ushort ParameterId, string Name)
    {
        public static readonly CurrentCalibrationDefinition Load = new(ProtocolConstants.PARAM_TYPE_CURRENT_CALIBRATION, "输入拉载标定");
        public static readonly CurrentCalibrationDefinition Feedback = new(ProtocolConstants.PARAM_TYPE_IN_CURRENT_CALIBRATION, "输入反馈电流标定");

        public byte IdHigh => (byte)(ParameterId >> 8);
        public byte IdLow => (byte)ParameterId;
    }
}
