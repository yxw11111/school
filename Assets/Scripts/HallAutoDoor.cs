using UnityEngine;

/// <summary>
/// 自动双开门：玩家（第一人称相机）靠近门洞到触发距离内时，
/// 两扇门绕各自铰链向室内平滑推开；离开后自动关闭。
/// 支持任意朝向的门洞（通过 baseYaw 与开合符号配置），门未开够时提供动态阻挡盒。
/// </summary>
public class HallAutoDoor : MonoBehaviour
{
    [Header("玩家相机")]
    public Transform playerCamera;

    [Header("门扇铰链（左/右）")]
    public Transform leftPivot;
    public Transform rightPivot;

    [Header("铰链闭合基准朝向（绕Y，度；校史馆门=0，东西门=±90）")]
    public float leftBaseYaw = 0f;
    public float rightBaseYaw = 0f;

    [Header("开启旋转符号（+1/-1，决定向室内推开的方向）")]
    public float leftOpenSign = 1f;
    public float rightOpenSign = -1f;

    [Header("门洞中心（世界坐标 X, Z）")]
    public Vector2 doorCenter;

    [Header("开合参数")]
    public float triggerDistance = 4.5f; // 靠近到此距离自动推开门
    public float openAngle = 88f;        // 最大开启角度（度）
    public float openSpeed = 3.2f;       // 开合速度（每秒进度 0→1）
    public float releaseFactor = 0.78f;  // 开启进度达到此值后放行通行

    [Header("门关闭时的动态阻挡盒（世界坐标：中心X, 中心Z, 半宽, 半深）")]
    public Vector4 doorBarrier;
    [Header("阻挡盒生效的最低脚底高度（-100 表示全高度生效）")]
    public float barrierMinY = -100f;

    [HideInInspector]
    public float OpenFactor { get; private set; }

    /// <summary>门尚未开够，仍应阻挡通行</summary>
    public bool BarrierActive { get { return OpenFactor < releaseFactor; } }

    void Update()
    {
        if (playerCamera == null || leftPivot == null || rightPivot == null) return;
        float dist = Vector2.Distance(
            new Vector2(playerCamera.position.x, playerCamera.position.z), doorCenter);
        float target = dist < triggerDistance ? 1f : 0f;
        OpenFactor = Mathf.MoveTowards(OpenFactor, target, openSpeed * Time.deltaTime);
        float a = OpenFactor * openAngle;
        leftPivot.localRotation = Quaternion.Euler(0f, leftBaseYaw + leftOpenSign * a, 0f);
        rightPivot.localRotation = Quaternion.Euler(0f, rightBaseYaw + rightOpenSign * a, 0f);
    }
}
