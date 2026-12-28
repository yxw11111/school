using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using System.Collections.Generic;

/// <summary>
/// 校园第一人称漫游控制器：点「开始漫游」后，视角从西门出发，
/// WASD/方向键移动，鼠标或 Q/E 转向，Shift 加速，R 返回西门。
/// </summary>
public class CampusWalkthrough : MonoBehaviour
{
    [Header("相机")]
    public Camera overheadCamera;
    public Camera fpCamera;

    [Header("界面")]
    public Canvas startCanvas;
    public Canvas hudCanvas;
    public Button startButton;

    [Header("起点（西门外，面向西门全貌）")]
    public Vector3 startPosition = new Vector3(125f, 2.2f, 6f);
    public Vector3 startEuler = new Vector3(0f, -90f, 0f);

    [Header("建筑/围墙碰撞盒 (x=世界中心X, y=世界中心Z, z=半宽, w=半深)")]
    public Vector4[] buildingColliders;

    [Header("河流碰撞（世界坐标折线；仅桥上可通行，不可涉水）")]
    public Vector2[] riverPath;
    public float riverHalfWidth = 3.5f;
    public Vector4[] bridgeRects; // 桥可通行区 (x=世界中心X, y=世界中心Z, z=半宽, w=半深)

    [Header("图书馆东西台阶（世界坐标：x=内缘X, y=中心Z, z=纵深, w=带符号顶高；符号表示向外延伸方向）")]
    public Vector4[] stairZones;

    [Header("校史馆小台阶（世界坐标：x=中心X, y=内缘Z(靠墙), z=纵深, w=顶高；沿世界-Z向外降低，3阶）")]
    public Vector4 annexStairZone;

    [Header("校史馆一楼展厅地面（世界坐标：x=中心X, y=中心Z, z=半宽, w=半深）")]
    public Vector4 hallFloorZone;
    public float hallFloorHeight = 0.9f;

    [Header("体育馆北侧看台阶梯（逻辑坐标：x=中心X, y=中心Z, z=内半径r0, w=每级径向宽；角度245~295，可逐级走上）")]
    public Vector4 gymBleacherZone;
    public float gymBleacherRise = 0.35f;
    public int gymBleacherRows = 4;

    [Header("校史馆/图书馆自动门（门未开够时动态阻挡通行）")]
    public HallAutoDoor[] autoDoors;

    [Header("碰撞盒生效高度区间（与 buildingColliders 一一对应；空=全高度）")]
    public float[] colliderMinY;
    public float[] colliderMaxY;

    [Header("图书馆内部区域（世界坐标：中心X, 中心Z, 半宽, 半深）")]
    public Vector4 libraryHallZone;
    public float libraryFloorBaseY = 4.6f;
    public float libraryFloorStep = 5.057f;
    public int librarySelectedFloor = 1;
    public float libraryCurrentFloorY = 4.6f;

    [Header("图书馆西北角折返楼梯间（世界坐标范围：minX,maxX,minZ,maxZ）")]
    public Vector4 stairwellZone;
    public float stairwellBaseY = 4.6f;
    public float stairwellFloorH = 5.057f;
    public int stairwellFloors = 8;
    public float stairwellRunZ0 = 3.5f, stairwellRunZ1 = 7.6f, stairwellDivLogicalX = -1.6f;

    [Header("语音导览（站上白色圆点自动播报，支持操场 + 校史馆 + 体育馆）")]
    public Vector3 fieldGuideCenter = new Vector3(-14f, 0f, -14f);   // 操场白色圆点（世界坐标）
    public float fieldGuideRadius = 1.6f;
    public string fieldGuideClipName = "field_guide";                // Assets/Resources/field_guide.mp3
    public Vector3 hallGuideCenter = new Vector3(-12.5f, 0f, 4.5f);  // 校史馆门内白色圆点（世界坐标）
    public float hallGuideRadius = 1.4f;
    public string hallGuideClipName = "hall_guide";                  // Assets/Resources/hall_guide.mp3
    public Vector3 gymGuideCenter = new Vector3(-34f, 0f, -52.6f);   // 体育馆南门洞内走廊入口白色圆点（世界坐标）
    public float gymGuideRadius = 1.4f;
    public string gymGuideClipName = "gym_guide";                    // Assets/Resources/gym_guide.mp3
    public TMPro.TextMeshProUGUI guideTipText;                       // 播报时的屏幕提示（可选）
    public GameObject guideTipPanel;                                 // 播报提示条背景（可选）

    [Header("图书馆各层语音导览（每层楼梯间门内白色圆点，站上去播报本层功能）")]
    public Vector3[] libraryFloorGuideCenters;                       // 世界坐标（含地面高度 Y，用于区分楼层）
    public float libraryFloorGuideRadius = 1.4f;
    public string[] libraryFloorGuideClipNames;                      // Assets/Resources/lib_floor_2f..9f.mp3
    public string[] libraryFloorGuideTips;

    [Header("讲解答题面板（讲解播完后随机出题）")]
    public Canvas quizCanvas;                                        // 答题面板 Canvas（默认隐藏）
    public TMPro.TextMeshProUGUI quizTitleText;                      // 面板标题
    public TMPro.TextMeshProUGUI quizQuestionText;                   // 题干
    public TMPro.TextMeshProUGUI quizFeedbackText;                   // 答题反馈
    public Button[] quizOptionButtons;                               // 4 个选项按钮
    public TMPro.TextMeshProUGUI[] quizOptionTexts;                  // 4 个选项文字
    public Button quizNextButton;                                    // 下一题 / 查看结果 / 关闭
    public TMPro.TextMeshProUGUI quizNextText;                       // 下一题按钮文字
    public Button quizCloseButton;                                   // 随时关闭

    /// <summary>UI（如楼层选择面板）打开时暂停第一人称移动</summary>
    public bool uiMode;
    public bool Started { get { return _started; } }

    [Header("Pico 左右手柄 · 总设置（键鼠操作完全保留）")]
    [Tooltip("总开关：关闭后完全沿用键盘鼠标操作")]
    public bool enableControllerInput = true;
    [Tooltip("优先读取 XR 左右手柄设备(InputDevices)；未连接时自动回退到下方 InputManager 轴")]
    public bool preferXRInputDevices = true;

    [Header("Pico 左手柄参数 · 移动")]
    public bool leftControllerEnabled = true;
    [Tooltip("左手柄摇杆水平轴（回退用，对应 InputManager 中的轴名）")]
    public string leftStickXAxis = "PicoLeftStickX";
    [Tooltip("左手柄摇杆垂直轴（回退用）")]
    public string leftStickYAxis = "PicoLeftStickY";
    [Range(0f, 0.5f)] public float leftStickDeadzone = 0.15f;
    public float leftStickWalkSpeed = 22f;
    public float leftStickRunSpeed = 52f;
    public bool invertLeftStickY = false;
    [Tooltip("左手柄扳机轴（按住加速，回退用）")]
    public string leftTriggerAxis = "PicoLeftTrigger";

    [Header("Pico 右手柄参数 · 转向 / 按键")]
    public bool rightControllerEnabled = true;
    [Tooltip("右手柄摇杆水平轴（控制左右转向）")]
    public string rightStickXAxis = "PicoRightStickX";
    [Tooltip("右手柄摇杆垂直轴（控制抬头/低头）")]
    public string rightStickYAxis = "PicoRightStickY";
    [Range(0f, 0.5f)] public float rightStickDeadzone = 0.15f;
    public float rightStickYawSpeed = 95f;
    public float rightStickPitchSpeed = 70f;
    public bool invertRightStickY = false;
    [Tooltip("右手柄扳机轴（回退用）")]
    public string rightTriggerAxis = "PicoRightTrigger";
    [Tooltip("确认键：开始漫游 / 答题选项确认（Pico A 键）")]
    public KeyCode controllerConfirmButton = KeyCode.JoystickButton0;
    [Tooltip("返回键：重置回西门 / 关闭答题（Pico B 键）")]
    public KeyCode controllerBackButton = KeyCode.JoystickButton1;
    [Tooltip("加速键：按住加速移动（Pico 左肩键）")]
    public KeyCode controllerRunButton = KeyCode.JoystickButton4;
    [Tooltip("答题面板用摇杆切换选项的防抖间隔（秒）")]
    public float controllerRepeatInterval = 0.22f;

    [Header("Pico VR 界面（仅 VR 启用时生效，桌面端画面不变）")]
    [Tooltip("VR 中自动把开始/答题 Canvas 移到头显前方，保证 Pico 内可见可点")]
    public bool autoWorldSpaceUIInVR = true;
    public float vrCanvasDistance = 2.6f;
    public float vrCanvasScale = 0.0024f;

    private bool _started;
    private float _yaw;
    private float _pitch;
    private int _quizHoverIndex;
    private float _controllerNavCooldown;
    private bool _prevXRConfirm;
    private bool _prevXRBack;

    private struct ControllerState
    {
        public float LeftX, LeftY, RightX, RightY;
        public bool LeftTrigger, RightTrigger;
        public bool ConfirmDown, BackDown, RunHeld;
    }

    private class GuideSpot
    {
        public Vector3 Center;
        public float Radius;
        public AudioSource Audio;
        public string Tip;
        public string QuizKey;   // 对应题库：field / hall / gym / library / floor_x
        public bool Inside;
        public bool Playing;     // 本次踩上圆点触发的播报是否仍在进行（离开圆点后仍为 true，直到播完或被打断）
        public bool QuizPending; // 本次播报结束后是否已弹出答题
    }
    private readonly List<GuideSpot> _guides = new List<GuideSpot>();

    // 题库：题目全部来自对应讲解词，每次随机抽题并打乱选项顺序
    private class QuizQuestion
    {
        public string Question;
        public string[] Options;
        public int Answer;
    }
    private static readonly QuizQuestion[] FieldQuizPool =
    {
        new QuizQuestion { Question = "北田径场也被同学们称为什么？",
            Options = new[] { "风雨操场", "风雨体育馆", "中心广场", "人工草坪" }, Answer = 0 },
        new QuizQuestion { Question = "环绕中央绿茵足球场的跑道是什么颜色？",
            Options = new[] { "火红色", "蓝色", "绿色", "白色" }, Answer = 0 },
        new QuizQuestion { Question = "跑道的东、西两端是什么形状？",
            Options = new[] { "半圆弯道", "直角转弯", "折线", "尖角" }, Answer = 0 },
        new QuizQuestion { Question = "跑道的南、北两侧是什么？",
            Options = new[] { "笔直的直道", "半圆弯道", "台阶", "斜坡" }, Answer = 0 },
        new QuizQuestion { Question = "操场紧邻哪一条河？",
            Options = new[] { "理工河", "甬江", "长江", "黄河" }, Answer = 0 },
        new QuizQuestion { Question = "操场斜前方是哪座明亮的建筑？",
            Options = new[] { "体育馆", "图书馆", "校史馆", "教学楼" }, Answer = 0 },
        new QuizQuestion { Question = "沿湖滨路漫步能看到哪两种植物相映成趣？",
            Options = new[] { "樱花与垂柳", "荷花与芦苇", "松柏与翠竹", "桂花与牡丹" }, Answer = 0 },
        new QuizQuestion { Question = "这里是同学们晨跑锻炼、举办什么运动会的地方？",
            Options = new[] { "田径运动会", "游泳比赛", "篮球联赛", "拔河比赛" }, Answer = 0 },
    };
    private static readonly QuizQuestion[] HallQuizPool =
    {
        new QuizQuestion { Question = "学校由哪两方于 2001 年携手创办？",
            Options = new[] { "宁波市与浙江大学", "杭州市与浙江大学", "宁波市与复旦大学", "浙江省与宁波大学" }, Answer = 0 },
        new QuizQuestion { Question = "学校在哪一年转设为公办本科高校并正式更名？",
            Options = new[] { "2020 年", "2001 年", "2012 年", "2024 年" }, Answer = 0 },
        new QuizQuestion { Question = "学校的校训是什么？",
            Options = new[] { "明德弘毅、开物启新", "求是创新", "厚德载物", "笃学力行" }, Answer = 0 },
        new QuizQuestion { Question = "学校立足哪里、依托谁？",
            Options = new[] { "立足宁波、依托浙大", "立足杭州、依托浙大", "立足宁波、依托北大", "立足浙江、依托浙大" }, Answer = 0 },
        new QuizQuestion { Question = "校史馆位于哪所高校？",
            Options = new[] { "浙大宁波理工学院", "浙江大学", "宁波大学", "浙江万里学院" }, Answer = 0 },
    };
    private static readonly QuizQuestion[] GymQuizPool =
    {
        new QuizQuestion { Question = "浙大宁波理工学院体育馆整体呈什么形状？",
            Options = new[] { "圆环形", "长方形", "正方形", "三角形" }, Answer = 0 },
        new QuizQuestion { Question = "体育馆外圆与内圆之间是什么？",
            Options = new[] { "圆形走廊", "露天跑道", "绿化带", "下沉广场" }, Answer = 0 },
        new QuizQuestion { Question = "体育馆的乒乓球桌摆放在哪一侧？",
            Options = new[] { "西侧", "东侧", "南侧", "北侧" }, Answer = 0 },
        new QuizQuestion { Question = "从圆形走廊进入中央球场，要穿过哪个方向的门？",
            Options = new[] { "南侧", "西侧", "东侧", "北侧" }, Answer = 0 },
        new QuizQuestion { Question = "中央球场的篮球场和羽毛球场是什么朝向？",
            Options = new[] { "东西朝向", "南北朝向", "斜向", "环形" }, Answer = 0 },
        new QuizQuestion { Question = "体育馆的观众席位于中央球场的哪一侧？",
            Options = new[] { "北侧", "南侧", "西侧", "东侧" }, Answer = 0 },
    };
    // 图书馆各楼层题库（题目全部来自对应楼层精简讲解词，key = floor_2 .. floor_9）
    private static readonly Dictionary<string, QuizQuestion[]> FloorQuizPools = InitFloorQuizPools();
    private static Dictionary<string, QuizQuestion[]> InitFloorQuizPools()
    {
        var pools = new Dictionary<string, QuizQuestion[]>();
        pools["floor_2"] = new[]
        {
            new QuizQuestion { Question = "二楼的大楼出入口与流通大厅设有哪些空间？",
                Options = new[] { "流通咨询台、学习中心、南书房，以及特藏室和档案馆", "求是报告厅与办公室", "考研自习室与报刊阅览室", "自然科学借阅室" }, Answer = 0 },
        };
        pools["floor_3"] = new[]
        {
            new QuizQuestion { Question = "三楼设有哪些部门与场所？",
                Options = new[] { "求是报告厅、办公室、系统部与数字化和学科服务部", "特藏室与档案馆", "外文图书借阅室", "自习室" }, Answer = 0 },
        };
        pools["floor_4"] = new[]
        {
            new QuizQuestion { Question = "四楼主要是哪两个空间？",
                Options = new[] { "考研自习室和人文社科借阅室（五）", "报刊阅览室和外文图书借阅室", "求是报告厅和办公室", "自然科学借阅室（一）（二）" }, Answer = 0 },
        };
        pools["floor_5"] = new[]
        {
            new QuizQuestion { Question = "五楼设有哪些空间？",
                Options = new[] { "考研自习室、报刊阅览室和外文图书借阅室", "自习室", "特藏室与档案馆", "人文社科借阅室（三）（四）" }, Answer = 0 },
        };
        pools["floor_6"] = new[]
        {
            new QuizQuestion { Question = "六楼主要是什么空间？",
                Options = new[] { "安静的自习室", "考研自习室", "外文图书借阅室", "求是报告厅" }, Answer = 0 },
        };
        pools["floor_7"] = new[]
        {
            new QuizQuestion { Question = "七楼是哪两个借阅室？",
                Options = new[] { "自然科学借阅室（一）和（二）", "人文社科借阅室（一）和（二）", "人文社科借阅室（三）和（四）", "外文图书借阅室与报刊阅览室" }, Answer = 0 },
        };
        pools["floor_8"] = new[]
        {
            new QuizQuestion { Question = "八楼是哪两个借阅室？",
                Options = new[] { "人文社科借阅室（三）和（四）", "自然科学借阅室（一）和（二）", "人文社科借阅室（一）和（二）", "考研自习室与自习室" }, Answer = 0 },
        };
        pools["floor_9"] = new[]
        {
            new QuizQuestion { Question = "九楼是哪两个借阅室？",
                Options = new[] { "人文社科借阅室（一）和（二）", "人文社科借阅室（三）和（四）", "自然科学借阅室（一）和（二）", "外文图书借阅室与报刊阅览室" }, Answer = 0 },
        };
        return pools;
    }

    // 图书馆综合题库：合并 2F~9F 各层讲解题目，出门时随机抽 1 题
    private static readonly QuizQuestion[] LibraryQuizPool = InitLibraryQuizPool();
    private static QuizQuestion[] InitLibraryQuizPool()
    {
        var list = new List<QuizQuestion>();
        foreach (var kv in FloorQuizPools)
            if (kv.Value != null) list.AddRange(kv.Value);
        return list.ToArray();
    }

    private readonly List<QuizQuestion> _quizQuestions = new List<QuizQuestion>();
    private int _quizIndex;
    private int _quizCorrect;
    private bool _quizAnswered;
    private bool _quizFinished;
    private string _quizKey;

    // 图书馆"进馆→出门"状态：逛完离开时弹出一次综合答题
    private bool _wasInsideLibrary;
    private bool _heardFloorGuideSinceEntry;

    private const float EyeHeight = 2.2f;
    private const float WalkSpeed = 22f;
    private const float RunSpeed = 52f;
    private const float MouseSens = 2.2f;
    private const float KeyTurnSpeed = 95f;
    private const float Bound = 145f;

    void Awake()
    {
        if (startCanvas != null) startCanvas.gameObject.SetActive(true);
        if (hudCanvas != null) hudCanvas.gameObject.SetActive(false);
        if (fpCamera != null) fpCamera.gameObject.SetActive(false);
        if (overheadCamera != null) overheadCamera.gameObject.SetActive(true);
        if (startButton != null) startButton.onClick.AddListener(StartWalkthrough);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void Start()
    {
        ResetToWestGate();
        InitGuides();
        SetupVRCanvasIfNeeded();
    }

    void InitGuides()
    {
        AddGuide(fieldGuideCenter, fieldGuideRadius, fieldGuideClipName, "正在播报：浙大宁波理工学院 · 北田径场（风雨操场）", "field");
        AddGuide(hallGuideCenter, hallGuideRadius, hallGuideClipName, "正在播报：浙大宁波理工学院 · 校史馆", "hall");
        AddGuide(gymGuideCenter, gymGuideRadius, gymGuideClipName, "正在播报：浙大宁波理工学院 · 体育馆", "gym");
        // 图书馆各层进门白色圆点（门牌 2F~9F，对应场景 1F~8F）
        if (libraryFloorGuideCenters != null && libraryFloorGuideClipNames != null)
        {
            int n = Mathf.Min(libraryFloorGuideCenters.Length, libraryFloorGuideClipNames.Length);
            for (int i = 0; i < n; i++)
            {
                string tip = libraryFloorGuideTips != null && i < libraryFloorGuideTips.Length
                    ? libraryFloorGuideTips[i]
                    : "正在播报：浙大宁波理工学院 · 图书馆 " + (i + 2) + "F";
                AddGuide(libraryFloorGuideCenters[i], libraryFloorGuideRadius,
                    libraryFloorGuideClipNames[i], tip, "floor_" + (i + 2));
            }
        }
        if (guideTipText != null) guideTipText.text = "";
        if (guideTipPanel != null) guideTipPanel.SetActive(false);
        if (quizCanvas != null) quizCanvas.gameObject.SetActive(false);
        BindQuizButtons();
    }

    void AddGuide(Vector3 center, float radius, string clipName, string tip, string quizKey)
    {
        var clip = Resources.Load<AudioClip>(clipName);
        if (clip == null)
        {
            Debug.LogWarning("[CampusWalkthrough] 未找到播报音频: Resources/" + clipName);
            return;
        }
        var audio = gameObject.AddComponent<AudioSource>();
        audio.clip = clip;
        audio.playOnAwake = false;
        audio.loop = false;
        audio.volume = 1f;
        audio.spatialBlend = 0f; // 2D 清晰播报，不受距离衰减
        _guides.Add(new GuideSpot { Center = center, Radius = radius, Audio = audio, Tip = tip, QuizKey = quizKey });
    }

    /// <summary>踩上任一白色圆点即播报一次，人离开后音频继续播完；播报自然结束后弹出随机答题，无需一直站在圆点上</summary>
    void CheckGuides()
    {
        if (_guides.Count == 0 || fpCamera == null) return;
        var p = fpCamera.transform.position;
        GuideSpot active = null;
        foreach (var g in _guides)
        {
            float dx = p.x - g.Center.x;
            float dz = p.z - g.Center.z;
            float dy = (p.y - EyeHeight) - g.Center.y; // 脚底与圆点所在楼面高度差：区分图书馆各层，避免上下层误触发
            bool inside = dx * dx + dz * dz <= g.Radius * g.Radius && Mathf.Abs(dy) <= 1.65f;
            if (inside && !g.Inside)
            {
                // 踩上圆点：停掉其它点的播报避免重叠（被打断的点不算听完，不弹题）
                foreach (var other in _guides)
                    if (other != g && other.Audio.isPlaying)
                    {
                        other.Audio.Stop();
                        other.Playing = false;
                        other.QuizPending = true;
                    }
                g.Audio.Stop();
                g.Audio.Play();
                g.Playing = true;
                g.QuizPending = false; // 重新播报，允许结束后再次出题
                if (g.QuizKey != null && g.QuizKey.StartsWith("floor_"))
                    _heardFloorGuideSinceEntry = true; // 记录本次进馆已听过楼层讲解，出门时弹出综合答题
                active = g;
            }
            // 离开圆点不再停止音频：播报会继续自然播完，随后自动弹题
            g.Inside = inside;
        }
        // 找到当前正在播报的点以显示对应提示，播报结束自动隐藏提示条
        GuideSpot speaking = null;
        foreach (var g in _guides)
        {
            if (!g.Playing || !g.Audio.isPlaying) continue;
            if (speaking == null || (active != null && g == active)) speaking = g;
        }
        if (speaking != null)
        {
            if (guideTipText != null) guideTipText.text = speaking.Tip;
            if (guideTipPanel != null) guideTipPanel.SetActive(true);
        }
        else
        {
            if (guideTipText != null) guideTipText.text = "";
            if (guideTipPanel != null) guideTipPanel.SetActive(false);
        }
        // 操场 / 校史馆 / 体育馆：播报自然结束后弹出随机答题面板（不要求人仍在圆点上）
        // 图书馆各楼层（floor_）不逐层弹题，改为逛完走出图书馆门时统一弹一次
        foreach (var g in _guides)
        {
            if (g.QuizKey == null || g.QuizKey.StartsWith("floor_")) continue;
            if (!g.Playing || g.QuizPending || g.Audio.isPlaying) continue;
            g.Playing = false;
            g.QuizPending = true;
            ShowQuiz(g.QuizKey);
            break;
        }
    }

    /// <summary>检测"逛完图书馆走出门"：从馆内到馆外时弹出一次图书馆综合答题</summary>
    void CheckLibraryExit()
    {
        if (fpCamera == null || libraryHallZone.z <= 0f) return;
        var p = fpCamera.transform.position;
        bool inside = InLibraryHall(p.x, p.z);
        if (inside)
        {
            _wasInsideLibrary = true;
            return;
        }
        if (!_wasInsideLibrary) return; // 上一帧也不在馆内，不算"出门"
        _wasInsideLibrary = false;
        if (_heardFloorGuideSinceEntry)
        {
            _heardFloorGuideSinceEntry = false;
            ShowQuiz("library");
        }
    }

    // ---------- 讲解答题面板 ----------
    void BindQuizButtons()
    {
        if (quizOptionButtons != null)
            for (int i = 0; i < quizOptionButtons.Length; i++)
            {
                int idx = i;
                if (quizOptionButtons[i] != null)
                    quizOptionButtons[i].onClick.AddListener(() => OnQuizOption(idx));
            }
        if (quizNextButton != null) quizNextButton.onClick.AddListener(OnQuizNext);
        if (quizCloseButton != null) quizCloseButton.onClick.AddListener(CloseQuiz);
    }

    void ShowQuiz(string key)
    {
        if (quizCanvas == null) return;
        _quizKey = key;
        QuizQuestion[] pool;
        if (key == "hall") pool = HallQuizPool;
        else if (key == "field") pool = FieldQuizPool;
        else if (key == "gym") pool = GymQuizPool;
        else if (key == "library") pool = LibraryQuizPool;
        else if (!FloorQuizPools.TryGetValue(key, out pool)) pool = FieldQuizPool;
        if (pool == null || pool.Length == 0) return;

        // 随机抽题（不重复），并打乱每题选项顺序
        var indices = new List<int>();
        for (int i = 0; i < pool.Length; i++) indices.Add(i);
        for (int i = indices.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            int t = indices[i]; indices[i] = indices[j]; indices[j] = t;
        }
        int count = 1; // 每次只随机出 1 题
        _quizQuestions.Clear();
        for (int i = 0; i < count; i++)
        {
            var src = pool[indices[i]];
            var opts = (string[])src.Options.Clone();
            int ans = src.Answer;
            for (int k = opts.Length - 1; k > 0; k--)
            {
                int j = Random.Range(0, k + 1);
                string ts = opts[k]; opts[k] = opts[j]; opts[j] = ts;
                if (k == ans) ans = j;
                else if (j == ans) ans = k;
            }
            _quizQuestions.Add(new QuizQuestion { Question = src.Question, Options = opts, Answer = ans });
        }
        _quizIndex = 0;
        _quizCorrect = 0;
        if (quizTitleText != null)
        {
            string place = key == "hall" ? "校史馆"
                : key == "field" ? "北田径场（风雨操场）"
                : key == "gym" ? "体育馆"
                : key == "library" ? "图书馆"
                : key.StartsWith("floor_") ? "图书馆 " + key.Substring(6) + "F"
                : "校园导览";
            quizTitleText.text = place + " · 讲解小问答";
        }

        SetupVRCanvasIfNeeded();
        quizCanvas.gameObject.SetActive(true);
        uiMode = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        LoadQuizQuestion();
    }

    void LoadQuizQuestion()
    {
        _quizAnswered = false;
        _quizFinished = false;
        _quizHoverIndex = 0;
        var q = _quizQuestions[_quizIndex];
        if (quizQuestionText != null)
            quizQuestionText.text = "第 " + (_quizIndex + 1) + " / " + _quizQuestions.Count + " 题\n" + q.Question;
        if (quizFeedbackText != null) quizFeedbackText.text = "";
        if (quizOptionTexts != null)
            for (int i = 0; i < quizOptionTexts.Length; i++)
                if (quizOptionTexts[i] != null)
                    quizOptionTexts[i].text = i < q.Options.Length
                        ? ((char)('A' + i) + ". " + q.Options[i]) : "";
        if (quizOptionButtons != null)
            for (int i = 0; i < quizOptionButtons.Length; i++)
            {
                if (quizOptionButtons[i] == null) continue;
                quizOptionButtons[i].gameObject.SetActive(i < q.Options.Length);
                quizOptionButtons[i].interactable = true;
                var img = quizOptionButtons[i].GetComponent<Image>();
                if (img != null) img.color = new Color(0.94f, 0.95f, 0.97f, 1f);
            }
        if (quizNextButton != null) quizNextButton.gameObject.SetActive(false);
    }

    void OnQuizOption(int idx)
    {
        if (quizCanvas == null || !quizCanvas.gameObject.activeSelf || _quizAnswered || _quizFinished) return;
        var q = _quizQuestions[_quizIndex];
        if (idx < 0 || idx >= q.Options.Length) return;
        _quizAnswered = true;
        bool correct = idx == q.Answer;
        if (correct) _quizCorrect++;
        if (quizOptionButtons != null)
            for (int i = 0; i < quizOptionButtons.Length; i++)
            {
                var btn = quizOptionButtons[i];
                if (btn == null) continue;
                btn.interactable = false;
                var img = btn.GetComponent<Image>();
                if (img == null) continue;
                if (i == q.Answer) img.color = new Color(0.55f, 0.85f, 0.58f, 1f);
                else if (i == idx) img.color = new Color(0.96f, 0.55f, 0.52f, 1f);
            }
        if (quizFeedbackText != null)
        {
            quizFeedbackText.text = correct
                ? "回答正确！"
                : "回答错误，正确答案是 " + ((char)('A' + q.Answer)) + "：" + q.Options[q.Answer];
            quizFeedbackText.color = correct
                ? new Color(0.20f, 0.56f, 0.28f)
                : new Color(0.72f, 0.24f, 0.22f);
        }
        if (quizNextButton != null)
        {
            quizNextButton.gameObject.SetActive(true);
            if (quizNextText != null) quizNextText.text = "关闭";
        }
    }

    void OnQuizNext()
    {
        CloseQuiz();
    }

    public void CloseQuiz()
    {
        if (quizCanvas != null) quizCanvas.gameObject.SetActive(false);
        uiMode = false;
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    void ResetToWestGate()
    {
        if (fpCamera == null) return;
        fpCamera.transform.position = startPosition;
        _yaw = startEuler.y;
        _pitch = startEuler.x;
        ApplyLook();
    }

    void ApplyLook()
    {
        if (fpCamera != null)
            fpCamera.transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
    }

    // ---------- Pico 左右手柄输入（参数见 Inspector；桌面端键鼠逻辑不变） ----------
    static float ApplyDeadzone(float v, float deadzone)
    {
        float a = Mathf.Abs(v);
        if (a <= deadzone) return 0f;
        return Mathf.Clamp((v - Mathf.Sign(v) * deadzone) / Mathf.Max(0.001f, 1f - deadzone), -1f, 1f);
    }

    static bool TryReadXRNode(XRNode node, out Vector2 stick, out float trigger,
        out bool primary, out bool secondary, out bool grip)
    {
        stick = Vector2.zero; trigger = 0f; primary = false; secondary = false; grip = false;
        var dev = InputDevices.GetDeviceAtXRNode(node);
        if (!dev.isValid) return false;
        bool ok = false;
        if (dev.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 ax)) { stick = ax; ok = true; }
        if (dev.TryGetFeatureValue(CommonUsages.trigger, out float tr)) { trigger = tr; ok = true; }
        if (dev.TryGetFeatureValue(CommonUsages.primaryButton, out bool pb)) { primary = pb; ok = true; }
        if (dev.TryGetFeatureValue(CommonUsages.secondaryButton, out bool sb)) { secondary = sb; ok = true; }
        if (dev.TryGetFeatureValue(CommonUsages.gripButton, out bool gb)) { grip = gb; ok = true; }
        return ok;
    }

    ControllerState ReadController()
    {
        var c = new ControllerState();
        if (!enableControllerInput) return c;

        // 回退：从 InputManager 中配置的左右手柄轴读取（joystick 1 / 2）
        if (leftControllerEnabled)
        {
            c.LeftX = ApplyDeadzone(Input.GetAxis(leftStickXAxis), leftStickDeadzone);
            c.LeftY = ApplyDeadzone(Input.GetAxis(leftStickYAxis), leftStickDeadzone) * (invertLeftStickY ? -1f : 1f);
            c.LeftTrigger = Input.GetAxis(leftTriggerAxis) > 0.35f;
        }
        if (rightControllerEnabled)
        {
            c.RightX = ApplyDeadzone(Input.GetAxis(rightStickXAxis), rightStickDeadzone);
            c.RightY = ApplyDeadzone(Input.GetAxis(rightStickYAxis), rightStickDeadzone) * (invertRightStickY ? -1f : 1f);
            c.RightTrigger = Input.GetAxis(rightTriggerAxis) > 0.35f;
        }

        // 优先：读取 XR 设备（Pico 左手柄 / 右手柄）
        bool xrConfirm = false, xrBack = false, xrRun = false;
        if (preferXRInputDevices)
        {
            if (leftControllerEnabled &&
                TryReadXRNode(XRNode.LeftHand, out Vector2 lStick, out float lTrig,
                    out bool lPrimary, out bool lSecondary, out bool lGrip))
            {
                c.LeftX = ApplyDeadzone(lStick.x, leftStickDeadzone);
                c.LeftY = ApplyDeadzone(lStick.y, leftStickDeadzone) * (invertLeftStickY ? -1f : 1f);
                c.LeftTrigger = c.LeftTrigger || lTrig > 0.35f || lGrip;
                xrRun = xrRun || lPrimary;
            }
            if (rightControllerEnabled &&
                TryReadXRNode(XRNode.RightHand, out Vector2 rStick, out float rTrig,
                    out bool rPrimary, out bool rSecondary, out bool rGrip))
            {
                c.RightX = ApplyDeadzone(rStick.x, rightStickDeadzone);
                c.RightY = ApplyDeadzone(rStick.y, rightStickDeadzone) * (invertRightStickY ? -1f : 1f);
                c.RightTrigger = c.RightTrigger || rTrig > 0.35f || rGrip;
                xrConfirm = rPrimary || rTrig > 0.75f;
                xrBack = rSecondary;
                xrRun = xrRun || rGrip;
            }
        }

        c.ConfirmDown = Input.GetKeyDown(controllerConfirmButton) || (xrConfirm && !_prevXRConfirm);
        c.BackDown = Input.GetKeyDown(controllerBackButton) || (xrBack && !_prevXRBack);
        c.RunHeld = Input.GetKey(controllerRunButton) || c.LeftTrigger || c.RightTrigger || xrRun;
        _prevXRConfirm = xrConfirm;
        _prevXRBack = xrBack;
        return c;
    }

    /// <summary>手柄操作开始界面与答题面板（不需要改 UI 布局，键鼠点击仍可用）</summary>
    void HandleControllerUI(ControllerState c)
    {
        if (!enableControllerInput) return;
        if (!_started)
        {
            if (c.ConfirmDown && startCanvas != null && startCanvas.gameObject.activeSelf)
                StartWalkthrough();
            return;
        }
        if (!uiMode || quizCanvas == null || !quizCanvas.gameObject.activeSelf) return;

        _controllerNavCooldown -= Time.deltaTime;
        int optCount = _quizQuestions.Count > _quizIndex ? _quizQuestions[_quizIndex].Options.Length : 0;
        if (optCount <= 0) return;
        _quizHoverIndex = Mathf.Clamp(_quizHoverIndex, 0, optCount - 1);

        if (!_quizAnswered && _controllerNavCooldown <= 0f)
        {
            float nav = Mathf.Abs(c.RightX) > 0.6f ? c.RightX : c.LeftX;
            if (Mathf.Abs(nav) > 0.6f)
            {
                _quizHoverIndex = (_quizHoverIndex + (nav > 0f ? 1 : optCount - 1)) % optCount;
                _controllerNavCooldown = controllerRepeatInterval;
            }
        }
        if (!_quizAnswered && quizOptionButtons != null)
        {
            for (int i = 0; i < quizOptionButtons.Length; i++)
            {
                var img = quizOptionButtons[i] != null ? quizOptionButtons[i].GetComponent<Image>() : null;
                if (img != null) img.color = i == _quizHoverIndex
                    ? new Color(0.78f, 0.88f, 1f, 1f)
                    : new Color(0.94f, 0.95f, 0.97f, 1f);
            }
        }
        if (c.ConfirmDown)
        {
            if (!_quizAnswered) OnQuizOption(_quizHoverIndex);
            else if (quizNextButton != null && quizNextButton.gameObject.activeSelf) OnQuizNext();
        }
        if (c.BackDown) CloseQuiz();
    }

    /// <summary>仅在 VR 已启用时把 Canvas 放到头显前方，保证 Pico 内能看到开始与答题界面；桌面端完全不变</summary>
    void SetupVRCanvasIfNeeded()
    {
        if (!autoWorldSpaceUIInVR || !XRSettings.enabled || fpCamera == null) return;
        Canvas[] canvases = { startCanvas, hudCanvas, quizCanvas };
        foreach (var c in canvases)
        {
            if (c == null || c.renderMode == RenderMode.WorldSpace) continue;
            c.renderMode = RenderMode.WorldSpace;
            c.worldCamera = fpCamera;
            c.transform.SetParent(fpCamera.transform, false);
            c.transform.localPosition = new Vector3(0f, 0f, vrCanvasDistance);
            c.transform.localRotation = Quaternion.identity;
            c.transform.localScale = Vector3.one * vrCanvasScale;
            var scaler = c.GetComponent<CanvasScaler>();
            if (scaler != null) scaler.enabled = false;
        }
    }

    public void StartWalkthrough()
    {
        if (_started) return;
        _started = true;
        if (startCanvas != null) startCanvas.gameObject.SetActive(false);
        if (hudCanvas != null) hudCanvas.gameObject.SetActive(true);
        if (overheadCamera != null) overheadCamera.gameObject.SetActive(false);
        if (fpCamera != null) fpCamera.gameObject.SetActive(true);
        SetupVRCanvasIfNeeded();
        ResetToWestGate();
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    void Update()
    {
        var ctrl = ReadController();
        HandleControllerUI(ctrl);
        if (!_started || uiMode || fpCamera == null) return;

        CheckGuides();      // 站上操场/校史馆/图书馆各层白色圆点自动语音播报
        CheckLibraryExit(); // 逛完图书馆走出门时弹出一次综合答题

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        if (Input.GetMouseButtonDown(0) && Cursor.lockState != CursorLockMode.Locked)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
        if (Input.GetKeyDown(KeyCode.R) || ctrl.BackDown) ResetToWestGate();

        // 转向：鼠标 + Q/E + 左右方向键 + 右手柄摇杆
        if (Cursor.lockState == CursorLockMode.Locked)
        {
            _yaw += Input.GetAxis("Mouse X") * MouseSens;
            _pitch -= Input.GetAxis("Mouse Y") * MouseSens;
        }
        if (Input.GetKey(KeyCode.Q)) _yaw -= KeyTurnSpeed * Time.deltaTime;
        if (Input.GetKey(KeyCode.E)) _yaw += KeyTurnSpeed * Time.deltaTime;
        if (Input.GetKey(KeyCode.LeftArrow)) _yaw -= KeyTurnSpeed * Time.deltaTime;
        if (Input.GetKey(KeyCode.RightArrow)) _yaw += KeyTurnSpeed * Time.deltaTime;
        if (rightControllerEnabled)
        {
            _yaw += ctrl.RightX * rightStickYawSpeed * Time.deltaTime;
            _pitch -= ctrl.RightY * rightStickPitchSpeed * Time.deltaTime;
        }
        _pitch = Mathf.Clamp(_pitch, -65f, 65f);
        ApplyLook();

        // 移动：W/S 前后，A/D 左右，上下方向键前后，左手柄摇杆
        float f = 0f, s = 0f;
        if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) f += 1f;
        if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) f -= 1f;
        if (Input.GetKey(KeyCode.D)) s += 1f;
        if (Input.GetKey(KeyCode.A)) s -= 1f;
        if (leftControllerEnabled)
        {
            f += ctrl.LeftY;
            s += ctrl.LeftX;
        }
        float inputMag = Mathf.Sqrt(f * f + s * s);
        if (inputMag > 1f) { f /= inputMag; s /= inputMag; }
        if (f == 0f && s == 0f) return;

        float keyboardSpeed = (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            ? RunSpeed : WalkSpeed;
        float controllerSpeed = ctrl.RunHeld ? leftStickRunSpeed : leftStickWalkSpeed;
        float speed = Mathf.Max(keyboardSpeed, controllerSpeed);
        Vector3 forward = new Vector3(Mathf.Sin(_yaw * Mathf.Deg2Rad), 0f, Mathf.Cos(_yaw * Mathf.Deg2Rad));
        Vector3 right = new Vector3(forward.z, 0f, -forward.x);
        Vector3 dir = (forward * f + right * s).normalized;

        // 分步推进：每步不超过 0.35m，杜绝高速/掉帧时穿过薄墙或桥扶手
        Vector3 delta = dir * speed * Time.deltaTime;
        int steps = Mathf.Max(1, Mathf.CeilToInt(delta.magnitude / 0.35f));
        Vector3 step = delta / steps;
        for (int stepIdx = 0; stepIdx < steps; stepIdx++)
        {
            Vector3 pos = fpCamera.transform.position + step;
            pos = ResolveCollision(pos);
            pos.x = Mathf.Clamp(pos.x, -Bound, Bound);
            pos.z = Mathf.Clamp(pos.z, -Bound, Bound);
            // 台阶高度跟随：走上图书馆东西两侧台阶或进入楼梯厅选层时相机随地面抬升
            float footY = pos.y - EyeHeight;
            pos.y = EyeHeight + StairHeightAt(pos.x, pos.z, footY);
            // 高层（2F 以上）禁止从东西门洞走出，避免瞬间掉到台阶高度（楼梯间与内部过道保持可走）
            if (footY > libraryFloorBaseY + 1.0f && InLibraryHall(pos.x, pos.z) && !InStairwell(pos.x, pos.z))
            {
                pos.x = Mathf.Clamp(pos.x, libraryHallZone.x - libraryHallZone.z + 0.8f,
                    libraryHallZone.x + libraryHallZone.z - 0.8f);
                pos.z = Mathf.Clamp(pos.z, libraryHallZone.y - libraryHallZone.w + 0.8f,
                    libraryHallZone.y + libraryHallZone.w - 0.8f);
            }
            fpCamera.transform.position = pos;
        }
    }

    /// <summary>(x,z) 是否位于图书馆内部区域</summary>
    public bool InLibraryHall(float x, float z)
    {
        return libraryHallZone.z > 0f &&
               Mathf.Abs(x - libraryHallZone.x) < libraryHallZone.z &&
               Mathf.Abs(z - libraryHallZone.y) < libraryHallZone.w;
    }

    /// <summary>(x,z) 是否位于西北角折返楼梯间</summary>
    public bool InStairwell(float x, float z)
    {
        return stairwellZone.z > 0f &&
               x >= stairwellZone.x && x <= stairwellZone.y &&
               z >= stairwellZone.z && z <= stairwellZone.w;
    }

    // 返回 (x,z) 处地面高度；不在台阶/展厅区返回 0
    float StairHeightAt(float x, float z, float footY)
    {
        // 西北角折返楼梯间：按当前脚底高度就近匹配踏步/平台高度，逐级步行上楼
        float sw = StairwellHeightAt(x, z, footY);
        if (sw >= 0f) return sw;
        // 体育馆北侧弧形看台：按半径分级升高，可逐级走上（逻辑角 245~295，中心由 gymBleacherZone 给出）
        float gh = GymBleacherHeightAt(x, z);
        if (gh > 0f) return gh;
        if (stairZones == null) return 0f;
        const int steps = 8;
        const float halfZ = 11.8f; // 台阶南北跨度半宽（含外侧斜栏）
        for (int i = 0; i < stairZones.Length; i++)
        {
            var s = stairZones[i];
            if (Mathf.Abs(z - s.y) > halfZ) continue;
            float side = s.w >= 0f ? 1f : -1f;   // 向外延伸方向（世界 X）
            float topH = Mathf.Abs(s.w);
            float d = (x - s.x) * side;           // 距内缘(靠主体)距离，0=最高，depth=最低
            if (d < -0.4f || d > s.z) continue;
            d = Mathf.Clamp(d, 0f, s.z);
            int lvl = Mathf.Clamp(Mathf.FloorToInt(d / (s.z / steps)), 0, steps - 1);
            return topH * (steps - lvl) / steps;   // 逐级降低
        }
        // 校史馆 3 阶小台阶（沿世界 -Z 向北延伸，靠墙最高、向外逐级降低）
        if (annexStairZone.z > 0f)
        {
            const int aSteps = 3;
            float halfW = 2.6f;
            if (Mathf.Abs(x - annexStairZone.x) < halfW)
            {
                float d = annexStairZone.y - z; // 距内缘(靠墙)距离
                if (d >= -0.3f && d <= annexStairZone.z)
                {
                    d = Mathf.Clamp(d, 0f, annexStairZone.z);
                    int lvl = Mathf.Clamp(Mathf.FloorToInt(d / (annexStairZone.z / aSteps)), 0, aSteps - 1);
                    return annexStairZone.w * (aSteps - lvl) / aSteps;
                }
            }
        }
        // 图书馆内部：按当前脚底高度就近吸附到某一层白色楼面（1F~8F），1F 校史馆展厅仍为 0.9
        if (InLibraryHall(x, z) || (hallFloorZone.z > 0f &&
            Mathf.Abs(x - hallFloorZone.x) < hallFloorZone.z &&
            Mathf.Abs(z - hallFloorZone.y) < hallFloorZone.w))
        {
            if (footY < libraryFloorBaseY - 1.4f) return hallFloorHeight;
            int fi = Mathf.Clamp(Mathf.RoundToInt((footY - libraryFloorBaseY) / libraryFloorStep), 0, 7);
            return libraryFloorBaseY + fi * libraryFloorStep;
        }
        return 0f;
    }

    // 体育馆北侧弧形看台表面高度（世界坐标 x,z）：转回逻辑坐标后按半径分级升高，可逐级走上
    float GymBleacherHeightAt(float x, float z)
    {
        if (gymBleacherZone.z <= 0f || gymBleacherRows <= 0) return 0f;
        float lx = -x, lz = z; // 转回逻辑坐标
        float dx = lx - gymBleacherZone.x, dz = lz - gymBleacherZone.y;
        float r = Mathf.Sqrt(dx * dx + dz * dz);
        float r0 = gymBleacherZone.z, stepW = gymBleacherZone.w;
        if (r < r0 || r > r0 + gymBleacherRows * stepW) return 0f;
        float ang = Mathf.Atan2(dz, dx) * Mathf.Rad2Deg;
        if (ang < 0f) ang += 360f;
        if (ang < 245f || ang > 295f) return 0f; // 仅北侧看台扇区
        int lvl = Mathf.Clamp(Mathf.FloorToInt((r - r0) / stepW), 0, gymBleacherRows - 1);
        return (lvl + 1) * gymBleacherRise;
    }

    // 折返楼梯间表面高度（世界坐标 x,z 与脚底 footY）：西跑向北升半层→北折返平台→东跑向南升半层→上一层南平台
    float StairwellHeightAt(float x, float z, float footY)
    {
        if (!InStairwell(x, z) || stairwellFloors <= 0) return -1f;
        float lx = -x, lz = z; // 转回逻辑坐标
        float halfH = stairwellFloorH * 0.5f;
        float t = Mathf.Clamp01((lz - stairwellRunZ0) / Mathf.Max(0.01f, stairwellRunZ1 - stairwellRunZ0));
        float best = -1f, bestDiff = 1e9f;
        for (int f = 0; f < stairwellFloors; f++)
        {
            float yF = stairwellBaseY + f * stairwellFloorH;
            float h;
            if (lz >= stairwellRunZ1) h = yF;                                  // 南平台（本层楼面）
            else if (lz <= stairwellRunZ0)
            {
                if (f >= stairwellFloors - 1) continue;
                h = yF + halfH;                                                // 北折返平台（半层高）
            }
            else if (lx < stairwellDivLogicalX)
            {
                if (f >= stairwellFloors - 1) continue;
                h = yF + (1f - t) * halfH;                                     // 西跑 A：南低(yF)→北高(yF+halfH)
            }
            else
            {
                if (f >= stairwellFloors - 1) continue;
                h = yF + halfH + t * halfH;                                    // 东跑 B：北低(yF+halfH)→南高(yF+floorH)
            }
            float diff = Mathf.Abs(h - footY);
            if (diff < stairwellFloorH * 0.72f && diff < bestDiff) { bestDiff = diff; best = h; }
        }
        return best;
    }

    Vector3 ResolveCollision(Vector3 pos)
    {
        if (buildingColliders == null) return pos;
        // 迭代收敛：建筑推出与河流阻挡互相校正，避免河流把人推入建筑或反之
        for (int iter = 0; iter < 3; iter++)
        {
            PushOutBuildings(ref pos);
            PushOutAutoDoors(ref pos);
            PushOutOfRiver(ref pos);
        }
        // 最后再校一次建筑与自动门，保证终点绝不在任何建筑/门柱/桥扶手/未开的门扇内
        PushOutBuildings(ref pos);
        PushOutAutoDoors(ref pos);
        return pos;
    }

    void PushOutAutoDoors(ref Vector3 pos)
    {
        if (autoDoors == null) return;
        float margin = 0.15f;
        for (int i = 0; i < autoDoors.Length; i++)
        {
            var door = autoDoors[i];
            if (door == null || !door.BarrierActive) continue;
            if (pos.y - EyeHeight < door.barrierMinY) continue;
            var c = door.doorBarrier;
            float dx = pos.x - c.x;
            float dz = pos.z - c.y;
            float hx = c.z + margin;
            float hz = c.w + margin;
            if (Mathf.Abs(dx) < hx && Mathf.Abs(dz) < hz)
            {
                float px = hx - Mathf.Abs(dx);
                float pz = hz - Mathf.Abs(dz);
                if (px < pz) pos.x = c.x + (dx >= 0f ? hx : -hx);
                else pos.z = c.y + (dz >= 0f ? hz : -hz);
            }
        }
    }

    void PushOutBuildings(ref Vector3 pos)
    {
        // 紧贴建筑墙体即可，不额外膨胀碰撞盒，保证建筑之间狭窄通道也能穿行
        float margin = 0.15f;
        float footY = pos.y - EyeHeight;
        for (int i = 0; i < buildingColliders.Length; i++)
        {
            if (colliderMinY != null && i < colliderMinY.Length &&
                (footY < colliderMinY[i] || footY > colliderMaxY[i])) continue;
            var c = buildingColliders[i];
            float dx = pos.x - c.x;
            float dz = pos.z - c.y;
            float hx = c.z + margin;
            float hz = c.w + margin;
            if (Mathf.Abs(dx) < hx && Mathf.Abs(dz) < hz)
            {
                float px = hx - Mathf.Abs(dx);
                float pz = hz - Mathf.Abs(dz);
                if (px < pz) pos.x = c.x + (dx >= 0f ? hx : -hx);
                else pos.z = c.y + (dz >= 0f ? hz : -hz);
            }
        }
    }

    void PushOutOfRiver(ref Vector3 pos)
    {
        // 河流：仅在桥面可通行，其余河段把人挡回岸边，避免涉水穿河
        if (riverPath == null || riverPath.Length < 2) return;
        bool onBridge = false;
        if (bridgeRects != null)
        {
            for (int i = 0; i < bridgeRects.Length; i++)
            {
                var b = bridgeRects[i];
                if (Mathf.Abs(pos.x - b.x) < b.z && Mathf.Abs(pos.z - b.y) < b.w)
                { onBridge = true; break; }
            }
        }
        if (onBridge) return;
        var p = new Vector2(pos.x, pos.z);
        float minDist = float.MaxValue;
        Vector2 closest = Vector2.zero;
        for (int i = 0; i < riverPath.Length - 1; i++)
        {
            var a = riverPath[i];
            var ab = riverPath[i + 1] - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(0.0001f, ab.sqrMagnitude));
            var q = a + ab * t;
            float d = Vector2.Distance(p, q);
            if (d < minDist) { minDist = d; closest = q; }
        }
        float safe = riverHalfWidth + 0.6f;
        if (minDist < safe)
        {
            var push = p - closest;
            if (push.sqrMagnitude < 0.0001f) push = Vector2.right;
            push.Normalize();
            pos.x = closest.x + push.x * safe;
            pos.z = closest.y + push.y * safe;
        }
    }
}
