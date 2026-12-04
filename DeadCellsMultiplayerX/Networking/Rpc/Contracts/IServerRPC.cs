namespace DeadCellsMultiplayerX.Networking.Rpc.Contracts;

using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Contracts.Lobby;
using DeadCellsMultiplayerX.Contracts.Protocol;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using PolyType;
using StreamJsonRpc;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
internal partial interface IServerRPC
{
    public sealed class AreaInfoRequest
    {
        public RectInt Rect { get; set; } = new();
        public int SubLevelId { get; set; }
    }
    /// <summary>
    /// 协议握手；必须是会话建立后的第一个调用。
    /// </summary>
    public Task<HelloResponse> Hello(HelloRequest request);

    /// <summary>
    /// 设置玩家信息
    /// </summary>
    /// <param name="info"></param>
    /// <returns></returns>
    public Task SetGuestInfo(GuestInfo info);

    /// <summary>
    /// Host 上传存档文件
    /// </summary>
    /// <param name="savedata"></param>
    /// <param name="length"></param>
    /// <returns></returns>
    public Task UploadSavedata(byte[] data);

    /// <summary>
    /// Guest 下载存档文件
    /// </summary>
    /// <returns></returns>
    public Task<byte[]> DownloadSavedata();

    /// <summary>
    /// 请求一个区域信息
    /// </summary>
    /// <param name="x"></param>
    /// <param name="y"></param>
    /// <param name="w"></param>
    /// <param name="h"></param>
    /// <returns></returns>
    public Task<byte[]> RequestAreaInfo(AreaInfoRequest request);

    /// <summary>提交下一关的选择（投票）</summary>
    /// <param name="vote">玩家的关卡选择</param>
    public Task SubmitLevelVote(LevelVote vote);

    /// <summary>
    /// 获取服务器时间
    /// </summary>
    /// <returns></returns>
    public Task<long> GetTimeStamp();

    public Task<bool> CheckVersion(string version);

    public Task Ping();

    /// <summary>
    /// 客户端每帧上传本地世界帧
    /// </summary>
    public Task UploadClientWorldFrame(ClientWorldFrame frame);

    public Task<bool> SubmitHeroCommands(HeroCommandMessage[] commands);

    /// <summary>
    /// 请求补发缺失的服务端世界帧;历史已淘汰时返回全量基线
    /// </summary>
    public Task<WorldFrameBundle> RequestWorldFrames(WorldFrameRangeRequest request);

    /// <summary>
    /// 请求全量世界基线
    /// </summary>
    public Task<WorldResync> RequestWorldResync(int knownEpoch);
}
