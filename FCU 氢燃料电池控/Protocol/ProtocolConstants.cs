using System;

namespace FCU_氢燃料电池控.Protocol
{
    /// <summary>
    /// 协议常量定义类 - 统一管理所有协议相关的魔法数字
    /// 创建日期: 2026-02-03
    /// </summary>
    public static class ProtocolConstants
    {
        #region 帧结构常量

        /// <summary>
        /// 帧头第一字节
        /// </summary>
        public const byte FRAME_HEADER1 = 0xAA;

        /// <summary>
        /// 帧头第二字节
        /// </summary>
        public const byte FRAME_HEADER2 = 0x55;

        /// <summary>
        /// CRC初始值
        /// </summary>
        public const ushort CRC_INIT_VALUE = 0xFFFF;

        /// <summary>
        /// CRC多项式
        /// </summary>
        public const ushort CRC_POLYNOMIAL = 0x1021;

        /// <summary>
        /// 最小帧长度（帧头2 + 地址1 + 功能码1 + 长度1 + CRC2）
        /// </summary>
        public const int MIN_FRAME_LENGTH = 7;

        /// <summary>共享应答窗口默认值（毫秒）。未保存过配置时使用。</summary>
        public const int SharedResponseWindowDefaultMs = 200;

        /// <summary>共享应答窗口下限（毫秒）。再短时，9600bps 上的正常应答也容易被判超时。</summary>
        public const int SharedResponseWindowMinMs = 50;

        /// <summary>共享应答窗口上限（毫秒）。不超过未改动的 5 秒排空/拉载手动/SOC 超时。</summary>
        public const int SharedResponseWindowMaxMs = 5000;

        private static volatile int _sharedResponseWindowMs = SharedResponseWindowDefaultMs;

        /// <summary>
        /// 普通 AA55 应答等待，以及结果未知后的迟到应答隔离窗口（毫秒）。
        /// 查询、参数写入确认、待机周期、输入拉载标定、手动风扇确认和共享设置门禁共用。
        /// 监控变旧、拉载手动、SOC 的 5 秒超时和升级应答的 2 秒超时不读本值。
        /// 查询和写入由固件主定时器（250ms）轮询判断，界面上观察到的超时不早于本值；
        /// 风扇手动确认在发出时取本值，由独立定时器计时。
        /// 由界面经 <see cref="TrySetSharedResponseWindowMs"/> 修改，<c>ResponseWindowSettings</c> 负责本机保存。
        /// </summary>
        public static int SharedResponseWindowMs => _sharedResponseWindowMs;

        /// <summary>
        /// 把共享应答窗口改成 <paramref name="milliseconds"/>。超出 50～5000 时保持原值并返回 false。
        /// </summary>
        public static bool TrySetSharedResponseWindowMs(int milliseconds)
        {
            if (milliseconds < SharedResponseWindowMinMs || milliseconds > SharedResponseWindowMaxMs)
            {
                return false;
            }

            _sharedResponseWindowMs = milliseconds;
            return true;
        }

        /// <summary>输入电流采样电阻规格。下位机固定按 2mΩ 换算，1.5mΩ 硬件由上位机在收发两端换算。</summary>
        public enum InputShuntMode
        {
            /// <summary>2mΩ：原有硬件，线上数值即实际电流。</summary>
            Shunt2mOhm = 0,

            /// <summary>1.5mΩ：同一线上数值对应的实际电流是 2mΩ 的 4/3。</summary>
            Shunt1p5mOhm = 1
        }

        private static volatile InputShuntMode _inputShunt = InputShuntMode.Shunt2mOhm;

        /// <summary>
        /// 当前输入采样电阻规格，默认 2mΩ。输入拉载电流的收发换算（<c>InputShuntScale</c>）读本值；
        /// 由界面经 <see cref="TrySetInputShunt"/> 修改，<c>InputShuntSettings</c> 负责本机保存。
        /// </summary>
        public static InputShuntMode InputShunt => _inputShunt;

        /// <summary>
        /// 切换输入采样电阻规格。只接受已定义的枚举值，其余保持原值并返回 false。
        /// </summary>
        public static bool TrySetInputShunt(InputShuntMode mode)
        {
            if (mode != InputShuntMode.Shunt2mOhm && mode != InputShuntMode.Shunt1p5mOhm)
            {
                return false;
            }

            _inputShunt = mode;
            return true;
        }

        #endregion

        #region 功能码定义

        /// <summary>
        /// 功能码：读取序列号
        /// </summary>
        public const byte FUNC_READ_SERIAL_NUMBER = 0x01;

        /// <summary>
        /// 功能码：设置压力参数
        /// </summary>
        public const byte FUNC_SET_PRESSURE_PARAMS = 0x02;

        /// <summary>
        /// 功能码：设置阀门参数
        /// </summary>
        public const byte FUNC_SET_VALVE_PARAMS = 0x03;

        /// <summary>
        /// 功能码：设置拉载参数
        /// </summary>
        public const byte FUNC_SET_LOAD_PARAMS = 0x04;

        /// <summary>
        /// 功能码：设置DCDC参数
        /// </summary>
        public const byte FUNC_SET_DCDC_PARAMS = 0x05;

        /// <summary>
        /// 功能码：设置风扇及温度参数
        /// </summary>
        public const byte FUNC_SET_FAN_TEMP_PARAMS = 0x06;

        /// <summary>
        /// 功能码：读取电堆信息
        /// </summary>
        public const byte FUNC_READ_STACK_INFO = 0x07;

        /// <summary>
        /// 0x87 电堆信息响应数据域固定 26 字节 (固件 fcu_protocol.c fcu_handle_read_stack_info: response[4]=0x1A)。
        /// [审查修复 P3] 上位机多处硬编码 26 的单一来源
        /// </summary>
        public const byte STACK_INFO_DATA_LENGTH = 26;

        /// <summary>
        /// 功能码：启动电堆
        /// </summary>
        public const byte FUNC_START_STACK = 0x08;

        /// <summary>
        /// 功能码：关闭电堆
        /// </summary>
        public const byte FUNC_STOP_STACK = 0x09;

        /// <summary>
        /// 功能码：读取配置参数
        /// </summary>
        public const byte FUNC_READ_CONFIG = 0x0A;

        /// <summary>
        /// 功能码：设置通用参数
        /// </summary>
        public const byte FUNC_SET_GENERAL_PARAMS = 0x0B;

        /// <summary>
        /// 功能码：修改设备地址
        /// </summary>
        public const byte FUNC_SET_DEVICE_ADDRESS = 0x0C;

        /// <summary>
        /// 功能码：设置BMS轮询使能 [SOC计划 §4.6] (数据域1B: 0=上位机接管BMS总线, 1=恢复固件轮询)
        /// 注意: 固件每次写Flash整页擦写, 仅允许会话级调用(连接/断开各一次), 禁止逐次握手
        /// </summary>
        public const byte FUNC_SET_BMS_POLL = 0x0D;

        /// <summary>
        /// 响应功能码：BMS轮询使能设置结果 (数据域1B结果码)
        /// </summary>
        public const byte RESP_BMS_POLL = 0x8D;

        /// <summary>
        /// 功能码：设置工作流程参数(purge/排水模式/拉载风扇) [SOC计划 §5.3] (数据域12B, 不含参数类型ID)
        /// </summary>
        public const byte FUNC_SET_FLOW_PARAMS = 0x0E;

        /// <summary>
        /// 响应功能码：工作流程参数设置结果 (数据域1B结果码)
        /// </summary>
        public const byte RESP_FLOW_PARAMS = 0x8E;

        /// <summary>
        /// 功能码：风扇手动运行控制（数据域2B：enable、duty）。
        /// 该指令只控制本次运行，不写入Flash；enable=0时duty被忽略。
        /// </summary>
        public const byte FUNC_SET_FAN_MANUAL = 0x0F;

        /// <summary>
        /// 响应功能码：风扇手动运行控制结果（数据域1B结果码）
        /// </summary>
        public const byte RESP_FAN_MANUAL = 0x8F;

        /// <summary>
        /// 功能码：设置 BMS/SOC 参数（数据域固定 5B，不含参数类型ID）。
        /// 写入 Flash 后需重启 FCU 生效。
        /// </summary>
        public const byte FUNC_SET_SOC_PARAMS = 0x10;

        /// <summary>
        /// 响应功能码：BMS/SOC 参数设置结果（数据域1B结果码）。
        /// </summary>
        public const byte RESP_SOC_PARAMS = 0x90;

        /// <summary>
        /// 历史IAP功能码：进入升级模式（仅旧固件，当前main同码为BMS缓存查询；数据域1B：confirm=0x01）[RS485协议 V5.2 §4.16]。
        /// 仅 OFF/FAULT 态接受；APP 应答 0x91 后约 50ms 安全停机+软复位进 Bootloader，
        /// 免断电重启。旧固件（V5.2 之前）无此功能码，上位机回退断电路径。
        /// </summary>
        public const byte FUNC_ENTER_IAP = 0x11;

        /// <summary>
        /// 历史IAP响应：进入升级模式结果（仅旧固件1B；当前main是18B BMS缓存）。
        /// </summary>
        public const byte RESP_ENTER_IAP = 0x91;

        // main@2c8be1d：同码的当前含义，旧IAP定义仅供离线保留文件使用。
        public const byte FUNC_READ_BMS_CACHE = 0x11;
        public const byte RESP_BMS_CACHE = 0x91;
        public const ushort PARAM_TYPE_STANDBY = 0x0902;

        /// <summary>
        /// 功能码：软件进入 Bootloader 升级请求（待测版固件 450V_FCU_NewPCB@99aedb7, fcu_protocol.h:85）。
        /// 单播专用（广播被固件静默拒绝）；数据域 1B 确认字节固定 0x01；仅完全停机 OFF 态接受。
        /// 注意与历史 FUNC_ENTER_IAP(0x11) 是不同接口：0x11 在本待测版仍是 BMS 缓存查询。
        /// </summary>
        public const byte FUNC_ENTER_BOOTLOADER = 0x12;

        /// <summary>
        /// 响应功能码：软件进入 Bootloader 结果（数据域 1B 错误码：0x00 接受 / 0x02 确认值错误(FCU_ERR_PARAM_INVALID)
        /// / 0x03 非OFF或设备忙(FCU_ERR_DEVICE_BUSY)）。固件先发本应答，等发送完成后写一次性升级标记并软复位（fcu_boot.c）。
        /// </summary>
        public const byte RESP_ENTER_BOOTLOADER = 0x92;

        /// <summary>0x12 升级请求确认字节（fcu_protocol.c fcu_handle_enter_bootloader: request[5]==0x01 才受理）</summary>
        public const byte ENTER_BL_CONFIRM = 0x01;

        /// <summary>0x92 应答等待超时。固件应答 8B@9600≈8ms，其内部 TX 完成守卫上限 1s(FCU_RS_485_RESPONSE_TIMEOUT_MS)，
        /// 主机取 2 倍裕量；超时视为旧固件无 0x12 处理或应答丢失，绝不继续进入擦写。</summary>
        public const int ENTER_BL_ACK_TIMEOUT_MS = 2000;

        /// <summary>
        /// 响应功能码：读取配置参数
        /// </summary>
        public const byte RESP_READ_CONFIG = 0x8A;

        /// <summary>
        /// 功能码：报警信息上报
        /// </summary>
        public const byte FUNC_ALARM_REPORT = 0xF0;

        /// <summary>
        /// 功能码：状态变更上报
        /// </summary>
        public const byte FUNC_STATE_CHANGE_REPORT = 0xF1;

        /// <summary>
        /// 功能码：拉载状态上报
        /// </summary>
        public const byte FUNC_LOAD_STATUS_REPORT = 0xF2;

        #endregion

        #region 参数类型ID定义

        /// <summary>
        /// 参数类型：压力参数
        /// </summary>
        public const ushort PARAM_TYPE_PRESSURE = 0x0101;

        /// <summary>
        /// 参数类型：阀门参数
        /// </summary>
        public const ushort PARAM_TYPE_VALVE = 0x0201;

        /// <summary>
        /// 参数类型：阀门扩展时序（固件 codex/configurable-valve-timing 分支，9×u16 大端 0.1s；
        /// 0x03 写入仅 OFF 态接受，0x0A 回读数据域=ID(2B)+子索引(1B)+9×u16）
        /// </summary>
        public const ushort PARAM_TYPE_VALVE_TIMING = 0x0202;

        /// <summary>
        /// 参数类型：DCDC参数
        /// </summary>
        public const ushort PARAM_TYPE_DCDC = 0x0301;
        public const ushort PARAM_TYPE_CURRENT_CALIBRATION = 0x0302;

        /// <summary>
        /// 参数类型：输入反馈电流标定（450V_FCU_NewPCB main@915171f，fcu_protocol.h FCU_PARAM_ID_IN_CURRENT_CALIBRATION）。
        /// IN-A通道k、b，线上布局同0x0302；0x05仅OFF写入，0x0A回读数据域=ID(2B)+子索引(1B)+k、b
        /// </summary>
        public const ushort PARAM_TYPE_IN_CURRENT_CALIBRATION = 0x0303;

        /// <summary>
        /// 参数类型：风扇及温度参数
        /// </summary>
        public const ushort PARAM_TYPE_FAN_TEMP = 0x0401;

        /// <summary>
        /// 参数类型：拉载时序参数
        /// </summary>
        public const ushort PARAM_TYPE_LOAD_SEQUENCE = 0x0501;

        /// <summary>
        /// 参数类型：拉载控制参数
        /// </summary>
        public const ushort PARAM_TYPE_LOAD_CONTROL = 0x0502;

        /// <summary>
        /// 参数类型：拉载启动参数
        /// </summary>
        public const ushort PARAM_TYPE_LOAD_STARTUP = 0x0503;

        /// <summary>
        /// 参数类型：拉载手动控制
        /// </summary>
        public const ushort PARAM_TYPE_LOAD_MANUAL = 0x0504;

        /// <summary>
        /// 参数类型：工作流程参数 [SOC计划 §5.3]
        /// </summary>
        public const ushort PARAM_TYPE_FLOW = 0x0601;

        /// <summary>
        /// 参数类型：BMS/SOC 参数。
        /// </summary>
        public const ushort PARAM_TYPE_SOC = 0x0701;

        /// <summary>
        /// 参数类型：通用参数
        /// </summary>
        public const ushort PARAM_TYPE_GENERAL = 0x0901;

        #endregion

        #region 拉载手动控制指令码定义（参数类型0x0504）

        /// <summary>
        /// 拉载控制指令：启动拉载
        /// </summary>
        public const byte LOAD_CMD_START = 0x10;

        /// <summary>
        /// 拉载控制指令：暂停拉载
        /// </summary>
        public const byte LOAD_CMD_PAUSE = 0x11;

        /// <summary>
        /// 拉载控制指令：继续拉载
        /// </summary>
        public const byte LOAD_CMD_RESUME = 0x12;

        /// <summary>
        /// 拉载控制指令：停止拉载
        /// </summary>
        public const byte LOAD_CMD_STOP = 0x13;

        /// <summary>
        /// 拉载控制指令：跳转到时序
        /// </summary>
        public const byte LOAD_CMD_JUMP_SEQUENCE = 0x14;

        /// <summary>
        /// 拉载控制指令：设置目标电流
        /// </summary>
        public const byte LOAD_CMD_SET_CURRENT = 0x15;

        /// <summary>
        /// 拉载控制指令：单步执行
        /// </summary>
        public const byte LOAD_CMD_STEP = 0x16;

        /// <summary>
        /// 拉载控制指令：重置拉载
        /// </summary>
        public const byte LOAD_CMD_RESET = 0x17;

        /// <summary>
        /// 拉载状态上报数据长度（14字节）
        /// </summary>
        public const int LOAD_STATUS_DATA_LENGTH = 14;

        #endregion

        #region 数据长度常量

        /// <summary>
        /// 压力参数数据长度（字节）- 含参数类型ID共18字节
        /// </summary>
        public const int PRESSURE_PARAMS_DATA_LENGTH = 18;

        /// <summary>
        /// 阀门参数数据长度（字节）- 含参数类型ID共12字节
        /// </summary>
        public const int VALVE_PARAMS_DATA_LENGTH = 12;

        /// <summary>
        /// DCDC参数数据长度（字节）- 含参数类型ID共6字节
        /// </summary>
        public const int DCDC_PARAMS_DATA_LENGTH = 6;

        /// <summary>
        /// 风扇及温度参数数据长度（字节）- 含参数类型ID共13字节
        /// </summary>
        public const int FAN_TEMP_PARAMS_DATA_LENGTH = 13;

        /// <summary>
        /// 通用参数数据长度（字节）- 含参数类型ID共4字节
        /// </summary>
        public const int GENERAL_PARAMS_DATA_LENGTH = 4;

        /// <summary>
        /// BMS/SOC 设置参数数据长度（字节，不含参数类型ID）。
        /// </summary>
        public const int SOC_PARAMS_DATA_LENGTH = 5;

        /// <summary>
        /// 修改设备地址数据长度（字节）
        /// </summary>
        public const int SET_DEVICE_ADDRESS_DATA_LENGTH = 1;

        #endregion

        #region 默认值常量

        /// <summary>
        /// 默认设备地址
        /// </summary>
        public const byte DEFAULT_DEVICE_ADDRESS = 0x01;

        /// <summary>
        /// 默认波特率
        /// </summary>
        public const int DEFAULT_BAUD_RATE = 9600;

        /// <summary>
        /// UI显示默认值（当数据无效时）
        /// </summary>
        public const string UI_DEFAULT_VALUE = "--";

        #endregion

        #region 错误码定义

        /// <summary>
        /// 错误码：成功
        /// </summary>
        public const byte ERR_SUCCESS = 0x00;

        /// <summary>
        /// 错误码：功能不支持
        /// </summary>
        public const byte ERR_FUNC_NOT_SUPPORT = 0x01;

        /// <summary>
        /// 错误码：参数错误
        /// </summary>
        public const byte ERR_PARAM_ERROR = 0x02;

        /// <summary>
        /// 错误码：设备忙
        /// </summary>
        public const byte ERR_DEVICE_BUSY = 0x03;

        /// <summary>
        /// 错误码：CRC校验失败
        /// </summary>
        public const byte ERR_CRC_FAILED = 0x04;

        /// <summary>
        /// 错误码：数据长度错误
        /// </summary>
        public const byte ERR_DATA_LENGTH = 0x05;

        /// <summary>
        /// 错误码：地址无效
        /// </summary>
        public const byte ERR_ADDRESS_INVALID = 0x06;

        /// <summary>
        /// 错误码：执行失败
        /// </summary>
        public const byte ERR_EXECUTION_FAILED = 0x07;

        /// <summary>
        /// 错误码：设备未就绪
        /// </summary>
        public const byte ERR_NOT_READY = 0x08;

        /// <summary>
        /// 错误码：存储失败
        /// </summary>
        public const byte ERR_SAVE_FAILED = 0x09;

        /// <summary>
        /// 错误码：权限不足
        /// </summary>
        public const byte ERR_NO_PERMISSION = 0x0A;

        #endregion

        #region OpenBLT XCP 常量
        // 依据: Boot-For-FCU @2a3904b (OpenBLT 移植, XCP over RS485)
        //   命令码 Source/xcp.h:166-208, 帧格式 Source/ARMCM4_STM32G4/rs232.c:150-308,
        //   波特率 App/blt_conf.h:98 (APP 侧 AA55 仍为 DEFAULT_BAUD_RATE=9600, 不另设常量)

        /// <summary>Bootloader XCP 波特率 (blt_conf.h:98, 2026-09-21 提交 2a3904b 改 57600; 再变更时只改此处)</summary>
        public const int XCP_BL_BAUD_RATE = 57600;

        /// <summary>XCP 最大 CTO 包长 (含命令码, plausibility.h:93/97)</summary>
        public const int XCP_MAX_CTO = 129;

        /// <summary>PROGRAM_MAX 定长数据 128B (xcp.c:1379 programLen=XCP_CTO_PACKET_LEN-1)</summary>
        public const int XCP_PROGRAM_MAX_DATA = 128;

        /// <summary>PROGRAM 命令单块数据上限 127B (xcp.c:1433-1437 超限拒绝)</summary>
        public const int XCP_PROGRAM_DATA_MAX = 127;

        /// <summary>响应包标识 PID_RES (xcp.h:142)</summary>
        public const byte XCP_PID_RES = 0xFF;

        /// <summary>错误包标识 PID_ERR (xcp.h:144)</summary>
        public const byte XCP_PID_ERR = 0xFE;

        /// <summary>CONNECT 命令码 (xcp.h:166)</summary>
        public const byte XCP_CMD_CONNECT = 0xFF;

        /// <summary>SYNCH 命令码 (xcp.h:174)</summary>
        public const byte XCP_CMD_SYNCH = 0xFC;

        /// <summary>SET_MTA 命令码 (xcp.h:180)</summary>
        public const byte XCP_CMD_SET_MTA = 0xF6;

        /// <summary>UPLOAD 命令码 (xcp.h:182)</summary>
        public const byte XCP_CMD_UPLOAD = 0xF5;

        /// <summary>PROGRAM_START 命令码 (xcp.h:198)</summary>
        public const byte XCP_CMD_PROGRAM_START = 0xD2;

        /// <summary>PROGRAM_CLEAR 命令码 (xcp.h:200)</summary>
        public const byte XCP_CMD_PROGRAM_CLEAR = 0xD1;

        /// <summary>PROGRAM 命令码 (xcp.h:202)</summary>
        public const byte XCP_CMD_PROGRAM = 0xD0;

        /// <summary>PROGRAM_RESET 命令码 (xcp.h:204)</summary>
        public const byte XCP_CMD_PROGRAM_RESET = 0xCF;

        /// <summary>PROGRAM_MAX 命令码 (xcp.h:208)</summary>
        public const byte XCP_CMD_PROGRAM_MAX = 0xC9;

        /// <summary>XCP 常规应答超时 (主机侧默认)</summary>
        public const int XCP_RESPONSE_TIMEOUT_MS = 1000;

        /// <summary>CONNECT 轮询单次应答等待；轮询实际周期 ≈ 此值 + XCP_CONNECT_POLL_INTERVAL_MS ≈ 150ms，
        /// 对 BL 复位后一次性门窗口 500ms(backdoor.c:45) 保持 3 倍裕度——周期一旦被 Windows 调度/
        /// USB 串口驱动抖动拉过 500ms 即错过窗口, 只能再次断电重试 [审查修复 P2]</summary>
        public const int XCP_CONNECT_WAIT_MS = 120;

        /// <summary>CONNECT 轮询发送间隔</summary>
        public const int XCP_CONNECT_POLL_INTERVAL_MS = 30;

        /// <summary>幂等命令 (PROGRAM_START/SET_MTA/PROGRAM_CLEAR/PROGRAM(0)) 失败重试次数。
        /// [审查修复 P2] BL 侧重发安全性: START 无状态副作用 (xcp.c:1300-1352)、SET_MTA 幂等
        /// (748-758)、CLEAR 重擦已擦扇区无害 (flash.c:336-372)。注意 PROGRAM(0) 重发仅覆盖
        /// 命令未达场景: 若 BL 已执行 NvmDone 而应答丢失, 重发会因 G4 FlashWriteBlock 无先擦
        /// 回 ERR_GENERIC——不损坏数据 (写入+校验字已完整), 报错后人工断电重启即恢复。</summary>
        public const int XCP_IDEMPOTENT_CMD_RETRIES = 2;

        /// <summary>幂等命令重试间隔</summary>
        public const int XCP_IDEMPOTENT_RETRY_DELAY_MS = 100;

        /// <summary>PROGRAM_CLEAR 整区擦除超时 (BL 逐扇区擦+喂狗, 实测后可调)</summary>
        public const int XCP_PROGRAM_CLEAR_TIMEOUT_MS = 10000;

        /// <summary>帧间隙超时, 半帧作废 (镜像 BL 侧 rs232.c:49 RS232_CTO_RX_PACKET_TIMEOUT_MS=200)</summary>
        public const int XCP_FRAME_GAP_TIMEOUT_MS = 200;

        /// <summary>[核查问题2修复] 应答超时后 SYNCH 同步屏障尝试次数: 超时意味着链路上可能仍有
        /// 旧应答在飞 (SET_MTA/PROGRAM* 成功应答同为单字节 0xFF, 无法区分归属), 重发前必须 SYNCH
        /// 且确认 [FE 00] (OpenBltXcpClient.IsSynchPositive), 两次尝试仍无确认即中止本次下载。</summary>
        public const int XCP_SYNCH_BARRIER_ATTEMPTS = 2;

        /// <summary>[核查问题2修复] SYNCH 屏障尝试间隔 (留给在途旧应答排空, 57600 下 1B≈0.17ms, 200ms 充裕)</summary>
        public const int XCP_SYNCH_BARRIER_RETRY_DELAY_MS = 200;

        /// <summary>
        /// XCP 错误码 → 中文描述 (xcp.h:148-162; 仅主机端可能遇到的条目)
        /// </summary>
        public static string GetXcpErrorDescription(byte code) => code switch
        {
            0x00 => "命令同步丢失",
            0x10 => "命令处理忙",
            0x20 => "未知命令",
            0x22 => "参数超范围",
            0x25 => "资源锁定(需解锁)",
            0x29 => "命令序列错误",
            0x31 => "编程/擦除通用错误",
            _ => $"未知XCP错误(0x{code:X2})"
        };

        #endregion

        #region 辅助方法

        /// <summary>
        /// 获取功能码描述
        /// </summary>
        /// <param name="functionCode">功能码</param>
        /// <returns>功能码描述</returns>
        public static string GetFunctionCodeDescription(byte functionCode)
        {
            return functionCode switch
            {
                FUNC_READ_SERIAL_NUMBER => "读取序列号",
                FUNC_SET_PRESSURE_PARAMS => "设置压力参数",
                FUNC_SET_VALVE_PARAMS => "设置阀门参数",
                FUNC_SET_LOAD_PARAMS => "设置拉载参数",
                FUNC_SET_DCDC_PARAMS => "设置DCDC参数",
                FUNC_SET_FAN_TEMP_PARAMS => "设置风扇及温度参数",
                FUNC_READ_STACK_INFO => "读取电堆信息",
                FUNC_START_STACK => "启动电堆",
                FUNC_STOP_STACK => "关闭电堆",
                FUNC_READ_CONFIG => "读取配置参数",
                FUNC_SET_GENERAL_PARAMS => "设置通用参数",
                FUNC_SET_DEVICE_ADDRESS => "修改设备地址",
                FUNC_SET_BMS_POLL => "设置BMS轮询使能",
                RESP_BMS_POLL => "BMS轮询使能响应",
                FUNC_SET_FLOW_PARAMS => "设置工作流程参数",
                RESP_FLOW_PARAMS => "工作流程参数响应",
                FUNC_SET_FAN_MANUAL => "风扇手动运行控制",
                RESP_FAN_MANUAL => "风扇手动运行控制响应",
                FUNC_SET_SOC_PARAMS => "设置BMS/SOC参数",
                RESP_SOC_PARAMS => "BMS/SOC参数设置响应",
                FUNC_READ_BMS_CACHE => "读取BMS缓存",
                RESP_BMS_CACHE => "BMS缓存响应（旧IAP同码须按长度区分）",
                FUNC_ENTER_BOOTLOADER => "软件进入Bootloader升级请求（待测版，仅OFF单播）",
                RESP_ENTER_BOOTLOADER => "软件进入Bootloader结果",
                FUNC_ALARM_REPORT => "报警信息上报",
                FUNC_STATE_CHANGE_REPORT => "状态变更上报",
                FUNC_LOAD_STATUS_REPORT => "拉载状态上报",
                _ => $"未知功能码(0x{functionCode:X2})"
            };
        }

        /// <summary>
        /// 获取错误码描述
        /// </summary>
        /// <param name="errorCode">错误码</param>
        /// <returns>错误码描述</returns>
        public static string GetErrorCodeDescription(byte errorCode)
        {
            return errorCode switch
            {
                ERR_SUCCESS => "成功",
                ERR_FUNC_NOT_SUPPORT => "功能不支持",
                ERR_PARAM_ERROR => "参数错误",
                ERR_DEVICE_BUSY => "设备忙",
                ERR_CRC_FAILED => "CRC校验失败",
                ERR_DATA_LENGTH => "数据长度错误",
                ERR_ADDRESS_INVALID => "地址无效",
                ERR_EXECUTION_FAILED => "执行失败",
                ERR_NOT_READY => "设备未就绪",
                ERR_SAVE_FAILED => "存储失败",
                ERR_NO_PERMISSION => "权限不足",
                _ => $"未知错误(0x{errorCode:X2})"
            };
        }

        /// <summary>
        /// 获取拉载状态描述
        /// </summary>
        /// <param name="loadState">拉载状态码</param>
        /// <returns>拉载状态描述</returns>
        public static string GetLoadStateDescription(byte loadState)
        {
            return loadState switch
            {
                0x00 => "未开始",
                0x01 => "进行中",
                0x02 => "完成",
                0x03 => "暂停",
                0x04 => "异常停止",
                0x05 => "锁定成功",
                0x06 => "锁定失败",
                _ => $"未知状态(0x{loadState:X2})"
            };
        }

        #endregion
    }
}
