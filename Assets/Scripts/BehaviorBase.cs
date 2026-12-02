using System;

// 标记行为要接管的身体部位，同时标记两项表示接管全身。
[Flags]
public enum BehaviorParts
{
    UpperBody = 1,
    LowerBody = 2
}

// 通过请求方区分行为自行退出和被其他行为打断。
public readonly struct BehaviorExitRequest
{
    public BehaviorBase RequestingBehavior { get; }
    public bool IsInterruption => RequestingBehavior != null;

    // 记录申请接管槽位的行为；默认请求没有请求方，表示询问自行退出。
    public BehaviorExitRequest(BehaviorBase requestingBehavior)
    {
        RequestingBehavior = requestingBehavior;
    }
}

// 定义角色行为占用的部位、启动与退出条件以及执行生命周期。
public abstract class BehaviorBase
{
    public BehaviorParts Parts { get; }

    // 固定该行为实例在运行期间占用的部位。
    protected BehaviorBase(BehaviorParts parts)
    {
        if (parts == 0 || (parts & ~(BehaviorParts.UpperBody | BehaviorParts.LowerBody)) != 0)
            throw new ArgumentOutOfRangeException(nameof(parts));

        Parts = parts;
    }

    // 根据本帧角色意图判断下一帧是否可以进入该行为。
    public abstract bool CanEnter();

    // 判断是否自行退出或允许本次启动请求打断，实际清理在 End 中执行。
    public abstract bool CanExit(BehaviorExitRequest request);

    // 进入已选定的行为，执行子类的开始逻辑。
    public void Enter()
    {
        OnStart();
    }

    // 初始化本次行为需要的状态。
    protected abstract void OnStart();

    // 推进已进入的行为一帧。
    public abstract void Update();

    // 结束本次行为并清理相关状态。
    public abstract void End();
}
