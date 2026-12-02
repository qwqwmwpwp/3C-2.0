using UnityEngine;

// 维护地面移动的走跑状态、单步相位和当前承重脚。
internal sealed class GroundGait
{
    private readonly GroundMoveSettings settings;
    private float phase;
    private bool running;
    private long stepsTaken;

    public bool IsRunning => running;
    public double StepPosition => stepsTaken + (double)phase; // 偶数步左脚落地，奇数步右脚落地。
    public float StepsPerSecond { get; private set; }

    // 绑定角色使用的步态速度阈值和步长参数。
    public GroundGait(GroundMoveSettings settings)
    {
        this.settings = settings;
    }

    // 重置落地起步时的步相和承重脚，初始由左脚承重。
    public void Reset()
    {
        phase = 0f;
        running = false;
        stepsTaken = 0;
        StepsPerSecond = 0f;
    }

    // 按地面实速切换走跑状态，用本帧估算的行进距离推进步相。
    public void Observe(float actualSpeed, float frameDuration)
    {
        float runExitSpeed = Mathf.Min(settings.RunExitSpeed, settings.RunEnterSpeed);
        running = running ? actualSpeed >= runExitSpeed : actualSpeed > settings.RunEnterSpeed;

        float stepLength = GetStepLength(actualSpeed);
        StepsPerSecond = actualSpeed / stepLength;
        float total = phase + actualSpeed * frameDuration / stepLength;
        int completedSteps = Mathf.FloorToInt(total);
        stepsTaken += completedSteps;
        phase = total - completedSteps;
    }

    // 按主动转向的夹角正弦在中性倍率与承重脚对应的侧向倍率之间连续插值。
    public float GetLateralWeight(float signedTurn)
    {
        bool rightFoot = (stepsTaken & 1L) != 0;
        bool insideFoot = rightFoot == (signedTurn > 0f);
        return Mathf.Lerp(1f, insideFoot ? 0.9f : 1.1f, Mathf.Abs(signedTurn));
    }

    // 在单步的起点、发力点、中点、卸力点和终点之间插值出各方向共用的发力倍率。
    public float GetPhaseWeight()
    {
        float start = running ? 0.85f : 1f;
        float drive = running ? 1.25f : 1.1f;
        float release = running ? 0.75f : 0.9f;

        if (phase < 0.15f)
            return Mathf.Lerp(start, drive, phase / 0.15f);
        if (phase < 0.50f)
            return Mathf.Lerp(drive, 1f, (phase - 0.15f) / 0.35f);
        if (phase < 0.80f)
            return Mathf.Lerp(1f, release, (phase - 0.50f) / 0.30f);

        return Mathf.Lerp(release, start, (phase - 0.80f) / 0.20f);
    }

    // 按低速、走速和跑速三个标定点插值计算单步距离。
    private float GetStepLength(float speed)
    {
        float walkSpeed = Mathf.Max(0.01f, settings.WalkSpeed);
        float runSpeed = Mathf.Max(walkSpeed + 0.01f, settings.RunSpeed);
        float stepLength = speed <= walkSpeed
            ? Mathf.Lerp(settings.StartStepLength, settings.WalkStepLength, speed / walkSpeed)
            : Mathf.Lerp(settings.WalkStepLength, settings.RunStepLength, Mathf.InverseLerp(walkSpeed, runSpeed, speed));
        return Mathf.Max(0.01f, stepLength);
    }
}
