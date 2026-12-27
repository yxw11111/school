using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.TextCore.LowLevel;
using TMPro;

/// <summary>
/// 浙大宁波理工学院 3D 校园场景生成器（精细版）
/// 依据手绘地图(2025年5月版)还原：一整条连贯河道、方正分隔的建筑、运动场、草地与校门。
/// 菜单: Tools -> 校园3D场景 -> 1. 生成校园立体场景
/// </summary>
public static class CampusSceneBuilder
{
    private const string ScenePath = "Assets/Scenes/Campus.unity";
    private const string MatDir = "Assets/Materials";
    private const string PreviewPath = @"C:\Users\15205\WorkBuddy\2026-12-22-14-01-31\campus_preview.png";
    private const string RebuildFlag = "Assets/Editor/.campus_rebuild.flag";
    private const string TmpFontPath = "Assets/Fonts/SimHeiSDF.asset";

    private static readonly Dictionary<string, Material> Mats = new Dictionary<string, Material>();
    private static Transform _root;
    private static Vector3 _camPos = new Vector3(0f, 172f, 182f);
    private static readonly List<Rect> ExcludeRects = new List<Rect>();
    private static readonly List<Vector3> ExcludeCircles = new List<Vector3>(); // x, z, r
    private static readonly List<Rect> BuildingRects = new List<Rect>();        // 建筑真实占地（裁剪石板路用）
    private static readonly List<Rect> FieldRects = new List<Rect>();           // 运动场地占地（石板路绕开，不分隔球场）
    private static readonly List<Vector4> BuildingColliders = new List<Vector4>(); // 世界中心X, 中心Z, 半宽, 半深
    private static readonly Dictionary<int, Vector2> ColliderHeightRanges = new Dictionary<int, Vector2>(); // 索引 -> (最小脚底Y, 最大脚底Y)，默认全高
    private static void AddCollider(Vector4 c, float minY = -100f, float maxY = 100f)
    {
        ColliderHeightRanges[BuildingColliders.Count] = new Vector2(minY, maxY);
        BuildingColliders.Add(c);
    }
    private static readonly List<Vector4> BridgeRects = new List<Vector4>();        // 桥面可通行区（世界坐标，与扶手内侧对齐）
    private static readonly List<Vector4> StairZones = new List<Vector4>();         // 图书馆台阶区（世界坐标：内缘X, 中心Z, 纵深, 带符号顶高）
    private static Vector4 AnnexStairZone;                                          // 校史馆3阶小台阶（世界坐标：中心X, 内缘Z, 纵深, 顶高）
    private static Vector4 HallFloorZone;                                           // 校史馆一楼展厅地面区（世界坐标：中心X, 中心Z, 半宽, 半深）
    private static float HallFloorHeight;                                           // 一楼展厅地面高度
    private static Vector4 GymBleacherZone;                                         // 体育馆北侧看台（逻辑坐标：中心X, 中心Z, 内半径r0, 每级径向宽）
    private static float GymBleacherRise = 0.35f;                                   // 看台每级升高
    private static int GymBleacherRows = 4;                                         // 看台级数
    private static Transform AutoDoorPivotNegX;                                     // 校史馆自动门：门扇朝 -X 的铰链（世界坐标）
    private static Transform AutoDoorPivotPosX;                                     // 校史馆自动门：门扇朝 +X 的铰链（世界坐标）
    private static Vector2 AutoDoorCenter;                                          // 校史馆自动门洞中心（世界坐标 X, Z）
    private static Vector4 AutoDoorBarrier;                                         // 自动门未开够时的动态阻挡盒
    private static readonly List<AutoDoorSpec> LibAutoDoors = new List<AutoDoorSpec>(); // 图书馆东西自动门
    private static Vector4 LibraryHallZone;                                         // 图书馆内部区域（世界坐标：中心X, 中心Z, 半宽, 半深）
    private static float LibraryFloorBaseY;                                         // 图书馆 1F 地面高度
    private static float LibraryFloorStep;                                          // 每层楼高
    private static readonly List<Vector3> LibraryFloorGuideCenters = new List<Vector3>(); // 图书馆各层楼梯间门内白色圆点（世界坐标含地面高度Y）
    private static Vector4 StairwellZone;                                           // 楼梯间范围（世界坐标：minX,maxX,minZ,maxZ）
    private static float StairwellBaseY;                                            // 楼梯起点高度（=plinth）
    private static float StairwellFloorH;                                           // 每层升高
    private static int StairwellFloors;                                             // 层数
    private static float StairwellRunZ0, StairwellRunZ1, StairwellDivLogicalX;      // 跑区 Z 范围与两跑分界(逻辑X)
    private static readonly List<StripSpec> PendingStrips = new List<StripSpec>(); // 延迟到建筑之后裁剪生成
    private static readonly List<StripSpec> PathSegments = new List<StripSpec>();  // 所有人行道线段（供树木避让，允许树在两端）
    private static readonly List<GameObject> TreeParts = new List<GameObject>();   // 所有树/灌木部件（供末尾统一校验清理）
    private static readonly List<Vector3> TreeSpecs = new List<Vector3>();         // x, z, 树冠水平半径
    private static readonly List<int> TreePartCounts = new List<int>();            // 每棵树/灌木对应的部件数
    private static int _riverConflicts;

    private struct StripSpec
    {
        public string Name;
        public float X1, Z1, X2, Z2, Width, Y;
        public string MatName;
        public bool Dashed;
        public bool IgnoreCut; // 贴墙通道等已精确避开建筑/跑道，跳过占地裁剪以免被操场包围盒误裁断
    }

    private struct AutoDoorSpec
    {
        public string Name;
        public Transform LeftPivot, RightPivot;
        public Vector2 Center;
        public Vector4 Barrier;
        public float BaseYaw, LeftSign, RightSign;
    }

    // 一整条连贯河道：从西北进入，沿北侧东行，绕过东北后沿东侧一路向南至南门
    private static readonly Vector2[] RiverPath =
    {
        new Vector2(-112, -47),
        new Vector2(-84, -50),
        new Vector2(-54, -48),
        new Vector2(-24, -46),
        new Vector2(6, -43),
        new Vector2(32, -37),
        new Vector2(50, -30),
        new Vector2(68, -22),
        new Vector2(80, -12),
        new Vector2(74, 0),
        new Vector2(62, 16),
        new Vector2(56, 36),
        new Vector2(54, 58),
        new Vector2(51, 84)
    };
    private const float RiverWidth = 7.0f;

    [InitializeOnLoad]
    public static class AutoBoot
    {
        static AutoBoot()
        {
            EditorApplication.update -= CheckRebuild;
            EditorApplication.update += CheckRebuild;
            if (File.Exists(ScenePath)) return;
            EditorApplication.delayCall += () =>
            {
                if (File.Exists(ScenePath)) return;
                try { BuildScene(false); }
                catch (Exception e) { Debug.LogError("[CampusSceneBuilder] 自动构建失败: " + e); }
            };
        }

        private static void CheckRebuild()
        {
            // 播放模式下绝不打断用户，只跳过重建检查
            if (Application.isPlaying) return;
            if (!File.Exists(RebuildFlag)) return;
            File.Delete(RebuildFlag);
            EditorApplication.delayCall += () =>
            {
                try { BuildScene(true); }
                catch (Exception e) { Debug.LogError("[CampusSceneBuilder] 重建失败: " + e); }
            };
        }
    }

    [MenuItem("Tools/校园3D场景/1. 生成校园立体场景")]
    public static void BuildMenu() { BuildScene(true); }

    [MenuItem("Tools/校园3D场景/2. 渲染俯视预览图")]
    public static void PreviewMenu() { RenderPreview(); }

    private static void EnsureDirs()
    {
        if (!AssetDatabase.IsValidFolder("Assets/Materials")) AssetDatabase.CreateFolder("Assets", "Materials");
        if (!AssetDatabase.IsValidFolder("Assets/Scenes")) AssetDatabase.CreateFolder("Assets", "Scenes");
    }

    private static Material Mat(string name, Color color, float smoothness = 0.12f, float metallic = 0f)
    {
        if (Mats.TryGetValue(name, out var m)) return m;
        string path = MatDir + "/" + name + ".mat";
        m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(m, path);
        }
        m.color = color;
        m.SetFloat("_Glossiness", smoothness);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Cull", 2f); // 双面，确保自定义带状/环形网格从上方可见
        EditorUtility.SetDirty(m);
        Mats[name] = m;
        return m;
    }

    private static Material M(string name)
    {
        if (Mats.TryGetValue(name, out var m)) return m;
        Debug.LogWarning("[CampusSceneBuilder] 未注册材质: " + name);
        return Mat("WallWhite", new Color(0.9f, 0.9f, 0.9f));
    }

    // 石板路材质：用世界坐标平铺石板贴图，保证任意尺寸路面石板大小一致、带砖缝
    private static Material StoneMat(string name, Color tint, float tileSize)
    {
        var m = Mat(name, tint);
        var shader = Shader.Find("Campus/StonePavement");
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/StonePaving.png");
        if (shader != null) m.shader = shader;
        if (tex != null)
        {
            m.SetTexture("_MainTex", tex);
            m.SetFloat("_TileSize", tileSize);
            m.SetColor("_Color", tint);
            m.SetFloat("_Glossiness", 0.12f);
        }
        EditorUtility.SetDirty(m);
        return m;
    }

    // 米白色格子地板材质：用世界坐标平铺程序化方格瓷砖，各层对齐、带砖缝
    private static Material GridFloorMat(string name, Color baseCol, Color altCol, Color lineCol, float cellSize)
    {
        var m = Mat(name, baseCol);
        var shader = Shader.Find("Campus/GridFloor");
        if (shader != null) m.shader = shader;
        m.SetColor("_BaseColor", baseCol);
        m.SetColor("_AltColor", altCol);
        m.SetColor("_LineColor", lineCol);
        m.SetFloat("_CellSize", cellSize);
        m.SetFloat("_LineWidth", 0.035f);
        m.SetFloat("_Glossiness", 0.18f);
        EditorUtility.SetDirty(m);
        return m;
    }

    // 冷色系壁纸墙壁材质：竖条纹 + 交错菱形花纹（非方格），与米白格子地板冷暖区分
    private static Material WallPatternMat(string name, Color baseCol, Color stripeCol, Color motifCol,
        float stripePeriod, float motifPeriod)
    {
        var m = Mat(name, baseCol);
        var shader = Shader.Find("Campus/WallPattern");
        if (shader != null) m.shader = shader;
        m.SetColor("_BaseColor", baseCol);
        m.SetColor("_StripeColor", stripeCol);
        m.SetColor("_MotifColor", motifCol);
        m.SetFloat("_StripePeriod", stripePeriod);
        m.SetFloat("_MotifPeriod", motifPeriod);
        m.SetFloat("_Glossiness", 0.14f);
        EditorUtility.SetDirty(m);
        return m;
    }

    private static void InitMaterials()
    {
        Mats.Clear();
        Mat("GroundGrass", new Color(0.90f, 0.88f, 0.74f)); // 保留（兼容）
        StoneMat("GroundPave", new Color(0.94f, 0.92f, 0.88f), 5.2f); // 除草地/河流外的整片石砖铺装
        Mat("LawnGrass", new Color(0.52f, 0.78f, 0.40f));      // 草地绿
        Mat("LawnDeep", new Color(0.45f, 0.72f, 0.38f));       // 深绿草坪
        Mat("LawnBorder", new Color(0.58f, 0.79f, 0.44f));
        StoneMat("Road", new Color(0.98f, 0.97f, 0.94f), 7f);        // 主路石板
        StoneMat("Footpath", new Color(0.30f, 0.31f, 0.33f), 4.2f);  // 人行道统一深灰石板（不发黑，区别于米白格子地板）
        Mat("RoadLine", new Color(0.99f, 0.99f, 0.96f));
        StoneMat("Plaza", new Color(0.96f, 0.93f, 0.86f), 5.5f);     // 广场石板
        Mat("Water", new Color(0.40f, 0.74f, 0.93f), 0.8f, 0.05f);
        Mat("WaterBank", new Color(0.66f, 0.83f, 0.58f));
        Mat("WallWhite", new Color(0.95f, 0.95f, 0.92f));
        Mat("WallCream", new Color(0.97f, 0.89f, 0.72f));
        Mat("WallBrick", new Color(0.76f, 0.44f, 0.35f));
        Mat("WallRedDorm", new Color(0.72f, 0.42f, 0.42f));
        Mat("WallBeige", new Color(0.91f, 0.77f, 0.56f));
        Mat("WallBlue", new Color(0.73f, 0.86f, 0.91f));
        Mat("RoofGrey", new Color(0.60f, 0.65f, 0.70f));
        Mat("RoofRed", new Color(0.72f, 0.36f, 0.33f));
        Mat("RoofBlue", new Color(0.46f, 0.65f, 0.81f));
        Mat("RoofGreen", new Color(0.44f, 0.68f, 0.45f));
        Mat("RoofDark", new Color(0.42f, 0.46f, 0.50f));
        Mat("Window", new Color(0.28f, 0.41f, 0.52f), 0.55f);
        Mat("Glass", new Color(0.55f, 0.76f, 0.86f), 0.85f, 0.1f);
        Mat("Track", new Color(0.88f, 0.36f, 0.28f));        // 塑胶跑道鲜红橙
        Mat("FieldGreen", new Color(0.38f, 0.72f, 0.42f));   // 足球场鲜绿
        Mat("FieldSand", new Color(0.86f, 0.79f, 0.63f));    // 田赛区浅沙
        Mat("SandPit", new Color(0.92f, 0.84f, 0.64f));      // 跳远沙坑
        Mat("CourtGreen", new Color(0.50f, 0.75f, 0.55f));
        Mat("CourtBlue", new Color(0.44f, 0.68f, 0.83f));
        Mat("LineWhite", new Color(0.98f, 0.98f, 0.96f));
        Mat("AudioDot", new Color(1f, 1f, 1f), 0.85f);              // 操场语音导览白色小圆点（醒目纯白）
        Mat("TreeTrunk", new Color(0.48f, 0.35f, 0.25f));
        Mat("TreeGreen1", new Color(0.34f, 0.62f, 0.35f));
        Mat("TreeGreen2", new Color(0.47f, 0.72f, 0.39f));
        Mat("TreeGreen3", new Color(0.28f, 0.54f, 0.33f));
        Mat("GateRed", new Color(0.79f, 0.25f, 0.23f));
        Mat("GateGold", new Color(0.94f, 0.78f, 0.36f), 0.4f, 0.3f);
        Mat("GateStone", new Color(0.62f, 0.69f, 0.72f));      // 西门青灰石砖
        Mat("GateStoneDark", new Color(0.46f, 0.53f, 0.57f));  // 西门深青灰线条
        Mat("GateRelief", new Color(0.74f, 0.78f, 0.78f));     // 西门浮雕浅灰
        Mat("GateRail", new Color(0.88f, 0.90f, 0.92f));       // 西门白色护栏
        Mat("AccentPurple", new Color(0.74f, 0.55f, 0.74f));
        Mat("Highlight", new Color(0.92f, 0.20f, 0.18f));
        Mat("Statue", new Color(0.42f, 0.46f, 0.50f), 0.4f, 0.3f);
        Mat("Fence", new Color(0.32f, 0.35f, 0.38f), 0.35f, 0.35f); // 围墙压顶/垛帽深灰
        Mat("CourtFenceGreen", new Color(0.16f, 0.56f, 0.26f), 0.35f, 0.45f); // 网球场绿色铁艺围栏栏杆
        Mat("WallFence", new Color(0.86f, 0.84f, 0.79f));            // 校园外围实体围墙墙身（浅灰米白）
        Mat("Lamp", new Color(0.35f, 0.38f, 0.42f), 0.4f, 0.4f);
        Mat("Flower", new Color(0.92f, 0.55f, 0.58f));
        Mat("SignBlue", new Color(0.09f, 0.40f, 0.78f), 0.30f, 0.12f);   // 蓝色指示牌牌面/箭头
        Mat("SignBlueDark", new Color(0.06f, 0.24f, 0.50f));              // 指示牌深蓝立柱/底座
        Mat("SignWhite", new Color(0.97f, 0.98f, 0.99f));                 // 指示牌白边/箭翼描边
        // 图书馆专用材质（按真实照片：深砖红 + 白色密集竖条窗 + 金色木色中庭 + 深玻璃）
        Mat("LibBrick", new Color(0.68f, 0.29f, 0.23f));
        Mat("LibStrip", new Color(0.96f, 0.95f, 0.92f), 0.25f);
        Mat("LibAtrium", new Color(0.80f, 0.58f, 0.32f), 0.35f, 0.1f);
        Mat("LibGlassDark", new Color(0.20f, 0.28f, 0.34f), 0.75f, 0.1f);
        StoneMat("LibStep", new Color(0.84f, 0.82f, 0.78f), 4.5f);
        // 校史馆一楼展厅专用材质
        StoneMat("HallFloor", new Color(0.92f, 0.86f, 0.74f), 3.2f);   // 展厅暖色石砖地面
        WallPatternMat("HallWall",
            new Color(0.78f, 0.85f, 0.89f),   // 雾蓝灰基色（冷色系，区别于暖米白地板）
            new Color(0.88f, 0.92f, 0.94f),   // 浅亮竖条纹
            new Color(0.63f, 0.74f, 0.80f),   // 深蓝灰菱形花纹
            0.6f, 1.2f);
        Mat("HallBoard", new Color(0.30f, 0.17f, 0.14f), 0.3f);        // 校史展板深红木底
        Mat("HallCab", new Color(0.62f, 0.72f, 0.78f), 0.85f, 0.1f);   // 展柜玻璃
        // 图书馆内部楼梯厅专用材质
        // 楼梯厅内墙：冷调雾蓝灰壁纸（竖条纹 + 交错菱形花纹，非方格），与米白格子地板冷暖对比
        WallPatternMat("LibInnerWall",
            new Color(0.72f, 0.81f, 0.86f),   // 雾蓝灰基色
            new Color(0.83f, 0.89f, 0.92f),   // 浅亮竖条纹
            new Color(0.56f, 0.68f, 0.76f),   // 深蓝灰菱形花纹
            0.6f, 1.2f);
        Mat("LibInnerFloor", new Color(0.86f, 0.84f, 0.79f));          // 各层浅色地砖
        GridFloorMat("LibWhiteFloor",
            new Color(0.97f, 0.95f, 0.90f),   // 米白色地砖
            new Color(0.94f, 0.91f, 0.85f),   // 交替格微深
            new Color(0.78f, 0.74f, 0.68f),   // 浅米灰砖缝
            1.35f);                            // 每格 1.35m
        Mat("LibWhiteCeil", new Color(0.99f, 0.99f, 0.98f));           // 各层白色天花板
        Mat("LibDeskWood", new Color(0.62f, 0.44f, 0.28f));            // 阅览桌木色
        Mat("LibStoolWood", new Color(0.50f, 0.35f, 0.22f));           // 凳子木色
        Mat("LibDoorWood", new Color(0.42f, 0.27f, 0.18f));            // 楼梯间门框深木色
        Mat("LibFloorCell", new Color(0.98f, 0.98f, 0.96f), 0.15f);    // 楼层白格（一格代表一层）
        Mat("LibFloorCellHi", new Color(0.95f, 0.80f, 0.36f), 0.25f);  // 白格数字/描边强调
        // 体育馆专用材质（按真实照片：圆形玻璃幕墙鼓形 + 灰色立体石块浮雕墙 + 钢桁架屋顶 + 木地板主馆 + 红色乒乓区 + 绿色羽毛球区）
        Mat("GymStone", new Color(0.60f, 0.62f, 0.63f), 0.18f);        // 外立面灰色立体石块浮雕墙
        Mat("GymStoneDark", new Color(0.24f, 0.27f, 0.30f), 0.25f);    // 下部深色玻璃/木格栅基座
        Mat("GymGlass", new Color(0.36f, 0.48f, 0.56f), 0.82f, 0.15f); // 弧形玻璃幕墙（深蓝灰反光）
        Mat("GymSteel", new Color(0.30f, 0.33f, 0.36f), 0.35f, 0.45f); // 钢桁架/幕墙竖框深灰钢
        Mat("GymRoof", new Color(0.76f, 0.78f, 0.79f), 0.22f);         // 浅灰屋面
        Mat("GymWood", new Color(0.82f, 0.66f, 0.44f), 0.30f);         // 主馆木地板
        Mat("GymRed", new Color(0.72f, 0.22f, 0.25f), 0.22f);          // 乒乓球区红地胶
        Mat("GymBadminton", new Color(0.20f, 0.52f, 0.36f), 0.20f);    // 羽毛球区绿地胶
        Mat("GymPingPong", new Color(0.20f, 0.30f, 0.62f), 0.35f);     // 乒乓球桌蓝面
        Mat("GymCorridor", new Color(0.85f, 0.84f, 0.80f), 0.22f);     // 弧形走廊水磨石地面
        Mat("GymBleacher", new Color(0.30f, 0.42f, 0.58f), 0.20f);     // 看台蓝色座椅
        Mat("GymBanner", new Color(0.80f, 0.18f, 0.16f), 0.20f);       // 场馆红色横幅
    }

    private static GameObject Obj(string name, Vector3 pos, Material mat, PrimitiveType type = PrimitiveType.Cube)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(_root, false);
        go.transform.position = new Vector3(-pos.x, pos.y, pos.z);
        var r = go.GetComponent<Renderer>();
        if (mat != null) r.sharedMaterial = mat;
        var col = go.GetComponent<Collider>();
        if (col != null) UnityEngine.Object.DestroyImmediate(col);
        return go;
    }

    private static GameObject Box(string name, float cx, float cz, float w, float d, float h, Material mat, float yBase = 0f, float rotY = 0f)
    {
        var go = Obj(name, new Vector3(cx, yBase + h * 0.5f, cz), mat, PrimitiveType.Cube);
        go.transform.localScale = new Vector3(w, h, d);
        go.transform.rotation = Quaternion.Euler(0f, -rotY, 0f);
        return go;
    }

    private static void Exclude(float cx, float cz, float w, float d)
    {
        ExcludeRects.Add(new Rect(cx - w * 0.5f - 1.2f, cz - d * 0.5f - 1.2f, w + 2.4f, d + 2.4f));
    }

    private static void ExcludeCircle(float cx, float cz, float r)
    {
        ExcludeCircles.Add(new Vector3(cx, cz, r));
    }

    // 计算点到河流中心折线的最小距离
    private static float DistToRiver(float x, float z)
    {
        var p = new Vector2(x, z);
        float min = float.MaxValue;
        for (int i = 0; i < RiverPath.Length - 1; i++)
        {
            Vector2 a = RiverPath[i], b = RiverPath[i + 1];
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(0.0001f, ab.sqrMagnitude));
            Vector2 closest = a + ab * t;
            min = Mathf.Min(min, Vector2.Distance(p, closest));
        }
        return min;
    }

    private static void CheckRiver(string name, float cx, float cz, float halfSize)
    {
        if (DistToRiver(cx, cz) < RiverWidth * 0.5f + halfSize + 0.5f)
        {
            _riverConflicts++;
            Debug.LogWarning("[CampusSceneBuilder] 建筑压河: " + name);
        }
    }

    /// <summary>方正建筑：主体 + 檐口 + 屋顶 + 分层窗户 + 可选入口台阶</summary>
    private static void Building(string name, float cx, float cz, float w, float d, float h,
        string wallMat, string roofMat = null, bool windows = true, bool entrance = false)
    {
        float half = Mathf.Max(w, d) * 0.5f;
        CheckRiver(name, cx, cz, half);
        Box(name, cx, cz, w, d, h, M(wallMat));
        // 檐口（屋顶下沿一圈）
        Box(name + "_檐口", cx, cz, w + 0.8f, d + 0.8f, 0.5f, M(roofMat ?? "RoofGrey"), h - 0.5f);
        if (roofMat != null)
            Box(name + "_屋顶", cx, cz, w + 0.4f, d + 0.4f, 0.8f, M(roofMat), h);
        // 屋顶设备
        if (h >= 9f)
        {
            Box(name + "_机房", cx - w * 0.2f, cz - d * 0.15f, Mathf.Min(4f, w * 0.22f), Mathf.Min(3f, d * 0.25f), 1.4f, M("RoofDark"), h + (roofMat != null ? 0.8f : 0f));
        }
        if (windows) AddWindows(name, cx, cz, w, d, h);
        if (entrance)
        {
            Box(name + "_门厅", cx, cz + d * 0.5f + 0.8f, Mathf.Min(6f, w * 0.35f), 1.6f, 3.4f, M("Glass"));
            Box(name + "_台阶", cx, cz + d * 0.5f + 2.0f, Mathf.Min(8f, w * 0.45f), 2.4f, 0.4f, M("Plaza"));
        }
        Exclude(cx, cz, w, d);
        // 记录逻辑坐标占地（供石板路裁剪，避免路带压到建筑下面）
        BuildingRects.Add(new Rect(cx - w * 0.5f, cz - d * 0.5f, w, d));
        // 记录世界坐标碰撞盒（Obj 对 X 取反）：-cx, cz, w/2, d/2
        BuildingColliders.Add(new Vector4(-cx, cz, w * 0.5f, d * 0.5f));
    }

    private static void AddWindows(string name, float cx, float cz, float w, float d, float h)
    {
        var wm = M("Window");
        int floors = Mathf.Max(1, Mathf.FloorToInt((h - 1.2f) / 3.0f));
        int colsX = Mathf.Clamp(Mathf.FloorToInt(w / 3.4f), 1, 10);
        int colsZ = Mathf.Clamp(Mathf.FloorToInt(d / 3.4f), 1, 7);
        float winW = 1.5f, winH = 1.55f;

        for (int f = 0; f < floors; f++)
        {
            float y = 1.7f + f * 3.0f;
            if (y + winH * 0.5f > h - 0.4f) break;
            for (int c = 0; c < colsX; c++)
            {
                float x = cx - w * 0.5f + (c + 0.5f) * (w / colsX);
                var g1 = Obj(name + "_窗", new Vector3(x, y, cz - d * 0.5f - 0.04f), wm);
                g1.transform.localScale = new Vector3(winW, winH, 0.08f);
                var g2 = Obj(name + "_窗", new Vector3(x, y, cz + d * 0.5f + 0.04f), wm);
                g2.transform.localScale = new Vector3(winW, winH, 0.08f);
            }
            for (int c = 0; c < colsZ; c++)
            {
                float z = cz - d * 0.5f + (c + 0.5f) * (d / colsZ);
                var g3 = Obj(name + "_窗", new Vector3(cx - w * 0.5f - 0.04f, y, z), wm);
                g3.transform.localScale = new Vector3(0.08f, winH, winW);
                var g4 = Obj(name + "_窗", new Vector3(cx + w * 0.5f + 0.04f, y, z), wm);
                g4.transform.localScale = new Vector3(0.08f, winH, winW);
            }
        }
    }

    private static void Tree(float x, float z, float scale = 1f, int variant = 0)
    {
        float h = (2.4f + (variant % 3) * 0.35f) * scale;
        var trunk = Obj("树干", new Vector3(x, h * 0.5f, z), M("TreeTrunk"), PrimitiveType.Cylinder);
        trunk.transform.localScale = new Vector3(0.42f * scale, h * 0.5f, 0.42f * scale);
        string gm = variant % 3 == 0 ? "TreeGreen1" : (variant % 3 == 1 ? "TreeGreen2" : "TreeGreen3");
        bool cone = variant % 4 == 0;
        var crown = Obj("树冠", new Vector3(x, h + 1.35f * scale, z), M(gm),
            PrimitiveType.Sphere);
        crown.transform.localScale = new Vector3(2.5f * scale, (cone ? 3.4f : 2.3f) * scale, 2.5f * scale);
        TreeParts.Add(trunk); TreeParts.Add(crown);
        TreeSpecs.Add(new Vector3(x, z, 1.25f * scale));
        TreePartCounts.Add(2);
    }

    private static void Bush(float x, float z, float scale = 1f)
    {
        var b = Obj("灌木", new Vector3(x, 0.7f * scale, z), M("TreeGreen2"), PrimitiveType.Sphere);
        b.transform.localScale = new Vector3(2.0f * scale, 1.2f * scale, 2.0f * scale);
        TreeParts.Add(b);
        TreeSpecs.Add(new Vector3(x, z, 1.0f * scale));
        TreePartCounts.Add(1);
    }

    // 所有建筑/围墙/场地/人行道生成完毕后统一校验：删除任何落在建筑占地内或压在人行道上（含树冠半径缓冲）的树/灌木，
    // 保证「树木不在建筑里面、不在人行道上」——包括操场环绕树、图书馆灌木及随机树；人行道两端允许留树
    private static int PruneTreesInsideBuildings()
    {
        int cursor = 0, removed = 0, removedPath = 0;
        for (int i = 0; i < TreeSpecs.Count; i++)
        {
            int cnt = TreePartCounts[i];
            var s = TreeSpecs[i];
            float r = s.z + 0.35f; // 树冠半径 + 缓冲
            bool inside = false;
            foreach (var br in BuildingRects)
            {
                float dx = Mathf.Max(Mathf.Max(br.xMin - s.x, 0f), s.x - br.xMax);
                float dz = Mathf.Max(Mathf.Max(br.yMin - s.y, 0f), s.y - br.yMax);
                if (dx * dx + dz * dz < r * r) { inside = true; break; }
            }
            // 球场/操场内（含树冠半径缓冲）不得有树：树冠不压到任何运动场地
            bool inField = false;
            foreach (var fr in FieldRects)
            {
                float dx = Mathf.Max(Mathf.Max(fr.xMin - s.x, 0f), s.x - fr.xMax);
                float dz = Mathf.Max(Mathf.Max(fr.yMin - s.y, 0f), s.y - fr.yMax);
                if (dx * dx + dz * dz < r * r) { inField = true; break; }
            }
            bool onPath = !inside && !inField && TreeOnPath(s.x, s.y, s.z);
            if (inside || inField || onPath)
            {
                for (int k = 0; k < cnt; k++)
                    if (TreeParts[cursor + k] != null) UnityEngine.Object.DestroyImmediate(TreeParts[cursor + k]);
                removed++;
                if (onPath) removedPath++;
            }
            cursor += cnt;
        }
        Debug.Log("[CampusSceneBuilder] 清理建筑内树木/灌木 " + removed + " 处（其中压人行道 " + removedPath + " 处）");
        return removed;
    }

    // 四棱锥（屋顶锥形采光天窗），逻辑坐标与 Obj 一致对 X 取反
    private static GameObject Pyramid(string name, float cx, float cz, float w, float d, float h, Material mat, float yBase = 0f)
    {
        var go = new GameObject(name);
        go.transform.SetParent(_root, false);
        go.transform.position = new Vector3(-cx, yBase, cz);
        float hw = w * 0.5f, hd = d * 0.5f;
        var mesh = new Mesh();
        mesh.vertices = new[]
        {
            new Vector3(-hw, 0f, -hd), new Vector3(hw, 0f, -hd),
            new Vector3(hw, 0f, hd), new Vector3(-hw, 0f, hd),
            new Vector3(0f, h, 0f)
        };
        mesh.triangles = new[]
        {
            0, 2, 1, 0, 3, 2,   // 底
            0, 1, 4, 1, 2, 4, 2, 3, 4, 3, 0, 4  // 四侧
        };
        mesh.RecalculateNormals();
        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        return go;
    }

    // 仅登记路带，等所有建筑建完后统一按建筑占地裁剪，避免石板路出现在建筑下面
    private static void Road(float x1, float z1, float x2, float z2, float width = 6f)
    {
        PendingStrips.Add(new StripSpec { Name = "道路", X1 = x1, Z1 = z1, X2 = x2, Z2 = z2, Width = width, Y = 0.02f, MatName = "Road", Dashed = true });
    }

    private static void PedPath(string name, float x1, float z1, float x2, float z2, float width = 3.2f, bool ignoreCut = false)
    {
        PendingStrips.Add(new StripSpec { Name = name, X1 = x1, Z1 = z1, X2 = x2, Z2 = z2, Width = width, Y = 0.03f, MatName = "Footpath", Dashed = false, IgnoreCut = ignoreCut });
        PathSegments.Add(new StripSpec { Name = name, X1 = x1, Z1 = z1, X2 = x2, Z2 = z2, Width = width, Y = 0.03f, MatName = "Footpath", Dashed = false });
    }

    // 折线人行道：沿河岸等斜向走廊，拆成细小的水平矩形段铺设（FlushStrips 按轴对齐裁剪），
    // 同时把真实斜线段登记到 PathSegments，供树木精确避让（允许树在两端）
    private static void PedPolyline(string name, Vector2[] pts, float width = 3.0f)
    {
        for (int i = 0; i < pts.Length - 1; i++)
        {
            Vector2 a = pts[i], b = pts[i + 1];
            float dx = b.x - a.x, dz = b.y - a.y;
            float len = Mathf.Sqrt(dx * dx + dz * dz);
            if (len < 0.01f) continue;
            PathSegments.Add(new StripSpec { Name = name, X1 = a.x, Z1 = a.y, X2 = b.x, Z2 = b.y, Width = width, Y = 0.03f, MatName = "Footpath", Dashed = false });
            bool horiz = Mathf.Abs(dx) >= Mathf.Abs(dz);
            int n = Mathf.Max(1, Mathf.CeilToInt((horiz ? Mathf.Abs(dx) : Mathf.Abs(dz)) / 0.8f));
            for (int k = 0; k < n; k++)
            {
                float t0 = (float)k / n, t1 = (float)(k + 1) / n;
                float xa = a.x + dx * t0, xb = a.x + dx * t1;
                float za = a.y + dz * t0, zb = a.y + dz * t1;
                // 按主轴铺轴对齐小矩形，法向宽度恒为 width + 斜向衔接，任意方向都均匀无锯齿
                float segW = horiz ? (width + Mathf.Abs(zb - za)) : (width + Mathf.Abs(xb - xa));
                if (horiz)
                {
                    float zc = (za + zb) * 0.5f;
                    PendingStrips.Add(new StripSpec { Name = name, X1 = xa - 0.15f, Z1 = zc, X2 = xb + 0.15f, Z2 = zc, Width = segW, Y = 0.03f, MatName = "Footpath", Dashed = false });
                }
                else
                {
                    float xc = (xa + xb) * 0.5f;
                    PendingStrips.Add(new StripSpec { Name = name, X1 = xc, Z1 = za - 0.15f, X2 = xc, Z2 = zb + 0.15f, Width = segW, Y = 0.03f, MatName = "Footpath", Dashed = false });
                }
            }
        }
    }

    // 树的树冠是否压到任意人行道：路段主体禁止压路（树冠半径+路半宽+缓冲），
    // 人行道两端外侧仅要求树冠不压到端点，允许树种在人行道两端
    private static bool TreeOnPath(float x, float z, float crownR)
    {
        foreach (var p in PathSegments)
        {
            float dx = p.X2 - p.X1, dz = p.Z2 - p.Z1;
            float len2 = dx * dx + dz * dz;
            if (len2 < 0.01f) continue;
            float t = ((x - p.X1) * dx + (z - p.Z1) * dz) / len2;
            float tc = Mathf.Clamp01(t);
            float cx = p.X1 + dx * tc, cz = p.Z1 + dz * tc;
            float dist = Mathf.Sqrt((x - cx) * (x - cx) + (z - cz) * (z - cz));
            float halfW = p.Width * 0.5f;
            // 主体(0<=t<=1)：树冠不得压路面；两端外侧：只要树冠不压端点，允许树在两端
            float thresh = (t >= 0f && t <= 1f) ? (halfW + crownR + 0.25f) : (crownR + 0.30f);
            if (dist < thresh) return true;
        }
        return false;
    }

    // 矩形差集：从 src 中减去 cut，返回最多 4 块不重叠矩形
    private static List<Rect> SubtractRect(Rect src, Rect cut)
    {
        var result = new List<Rect>();
        float ixMin = Mathf.Max(src.xMin, cut.xMin), ixMax = Mathf.Min(src.xMax, cut.xMax);
        float iyMin = Mathf.Max(src.yMin, cut.yMin), iyMax = Mathf.Min(src.yMax, cut.yMax);
        if (ixMax - ixMin <= 0.001f || iyMax - iyMin <= 0.001f) { result.Add(src); return result; }
        Rect inter = new Rect(ixMin, iyMin, ixMax - ixMin, iyMax - iyMin);
        if (inter.yMin > src.yMin) result.Add(new Rect(src.xMin, src.yMin, src.width, inter.yMin - src.yMin));
        if (inter.yMax < src.yMax) result.Add(new Rect(src.xMin, inter.yMax, src.width, src.yMax - inter.yMax));
        if (inter.xMin > src.xMin) result.Add(new Rect(src.xMin, inter.yMin, inter.xMin - src.xMin, inter.height));
        if (inter.xMax < src.xMax) result.Add(new Rect(inter.xMax, inter.yMin, src.xMax - inter.xMax, inter.height));
        return result;
    }

    // 生成路带：按建筑占地裁掉压在楼下的部分，只在建筑之外铺石砖
    private static void FlushStrips()
    {
        float pad = 0.35f; // 建筑与人行道之间留清晰间隙，避免压在建筑下面或贴边穿插
        var cuts = new List<Rect>();
        foreach (var br in BuildingRects)
            cuts.Add(new Rect(br.xMin - pad, br.yMin - pad, br.width + pad * 2f, br.height + pad * 2f));
        foreach (var fr in FieldRects)
            cuts.Add(new Rect(fr.xMin - pad, fr.yMin - pad, fr.width + pad * 2f, fr.height + pad * 2f));

        foreach (var s in PendingStrips)
        {
            var a = new Vector2(s.X1, s.Z1);
            var b = new Vector2(s.X2, s.Z2);
            var mid = (a + b) * 0.5f;
            float len = Vector2.Distance(a, b);
            bool horizontal = Mathf.Abs(b.x - a.x) >= Mathf.Abs(b.y - a.y);
            // 路带包围盒（逻辑坐标）
            float wBox = horizontal ? (len + s.Width * 0.2f) : s.Width;
            float dBox = horizontal ? s.Width : (len + s.Width * 0.2f);
            var pieces = new List<Rect> { new Rect(mid.x - wBox * 0.5f, mid.y - dBox * 0.5f, wBox, dBox) };
            if (!s.IgnoreCut)
            {
                foreach (var cut in cuts)
                {
                    var next = new List<Rect>();
                    foreach (var p in pieces) next.AddRange(SubtractRect(p, cut));
                    pieces = next;
                    if (pieces.Count == 0) break;
                }
            }
            foreach (var p in pieces)
            {
                if (p.width < 0.25f || p.height < 0.25f) continue;
                Box(s.Name, p.center.x, p.center.y, p.width, p.height, 0.12f, M(s.MatName), s.Y);
            }
            // 中线虚线：逐段判断中心是否落到建筑/球场内
            if (s.Dashed)
            {
                int dashes = Mathf.Max(1, Mathf.FloorToInt(len / 9f));
                for (int i = 0; i < dashes; i++)
                {
                    float t = (i + 0.5f) / dashes;
                    var q = Vector2.Lerp(a, b, t);
                    bool inside = false;
                    foreach (var cut in cuts)
                        if (q.x > cut.xMin - 0.3f && q.x < cut.xMax + 0.3f && q.y > cut.yMin - 0.3f && q.y < cut.yMax + 0.3f) { inside = true; break; }
                    if (inside) continue;
                    Box("道路中线", q.x, q.y, horizontal ? 3.2f : 0.22f, horizontal ? 0.22f : 3.2f, 0.13f, M("RoadLine"), 0.03f);
                }
            }
        }
        PendingStrips.Clear();
    }

    // 铺装矩形空地：按建筑/场地占地裁剪，绝不压在建筑下面
    private static void ClippedRect(string name, float x1, float z1, float x2, float z2, float yBase, float h, string matName)
    {
        float pad = 0.35f;
        var cuts = new List<Rect>();
        foreach (var br in BuildingRects)
            cuts.Add(new Rect(br.xMin - pad, br.yMin - pad, br.width + pad * 2f, br.height + pad * 2f));
        foreach (var fr in FieldRects)
            cuts.Add(new Rect(fr.xMin - pad, fr.yMin - pad, fr.width + pad * 2f, fr.height + pad * 2f));
        float rx = Mathf.Min(x1, x2), rz = Mathf.Min(z1, z2);
        var pieces = new List<Rect> { new Rect(rx, rz, Mathf.Abs(x2 - x1), Mathf.Abs(z2 - z1)) };
        foreach (var cut in cuts)
        {
            var next = new List<Rect>();
            foreach (var p in pieces) next.AddRange(SubtractRect(p, cut));
            pieces = next;
            if (pieces.Count == 0) break;
        }
        foreach (var p in pieces)
        {
            if (p.width < 0.25f || p.height < 0.25f) continue;
            Box(name, p.center.x, p.center.y, p.width, p.height, h, M(matName), yBase);
        }
    }

    private static void CreateRibbon(string name, Vector2[] points, float width, float y, Material mat)
    {
        var src = new Vector2[points.Length];
        for (int i = 0; i < points.Length; i++) src[i] = new Vector2(-points[i].x, points[i].y);
        points = src;
        var smooth = new List<Vector2>();
        for (int i = 0; i < points.Length - 1; i++)
        {
            Vector2 p0 = points[Mathf.Max(0, i - 1)];
            Vector2 p1 = points[i];
            Vector2 p2 = points[i + 1];
            Vector2 p3 = points[Mathf.Min(points.Length - 1, i + 2)];
            for (int s = 0; s < 10; s++)
                smooth.Add(CatmullRom(p0, p1, p2, p3, s / 10f));
        }
        smooth.Add(points[points.Length - 1]);

        var verts = new Vector3[smooth.Count * 2];
        var tris = new int[(smooth.Count - 1) * 6];
        for (int i = 0; i < smooth.Count; i++)
        {
            Vector2 prev = smooth[Mathf.Max(0, i - 1)];
            Vector2 next = smooth[Mathf.Min(smooth.Count - 1, i + 1)];
            Vector2 dir = (next - prev).normalized;
            Vector2 n = new Vector2(-dir.y, dir.x);
            float half = width * 0.5f;
            verts[i * 2] = new Vector3(smooth[i].x + n.x * half, y, smooth[i].y + n.y * half);
            verts[i * 2 + 1] = new Vector3(smooth[i].x - n.x * half, y, smooth[i].y - n.y * half);
            if (i < smooth.Count - 1)
            {
                int k = i * 6;
                tris[k] = i * 2; tris[k + 1] = i * 2 + 2; tris[k + 2] = i * 2 + 1;
                tris[k + 3] = i * 2 + 1; tris[k + 4] = i * 2 + 2; tris[k + 5] = i * 2 + 3;
            }
        }
        var mesh = new Mesh { name = name };
        mesh.vertices = verts;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        var go = new GameObject(name);
        go.transform.SetParent(_root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
    }

    private static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * ((2f * p1) + (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }

    // ===== 体育馆圆形几何辅助 =====
    // 约定：逻辑角度 a（度），0=东(+X)、90=南(+Z)、180=西(-X)、270=北(-Z)；
    // 逻辑点 (cx+cos a*r, cz+sin a*r) 经 Obj 的 X 取反后落到世界 (-cx-cos a*r, cz+sin a*r)。
    private static void EmitMesh(string name, Vector3[] verts, int[] tris, Material mat)
    {
        var mesh = new Mesh { name = name };
        mesh.vertices = verts;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        var go = new GameObject(name);
        go.transform.SetParent(_root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
    }

    // 水平扇形实心填充（法线朝上）
    private static void CreateArcDisk(string name, float cx, float cz, float r,
        float a0, float a1, float y, Material mat, int seg = 64)
    {
        cx = -cx;
        int n = Mathf.Max(2, Mathf.RoundToInt(seg * Mathf.Abs(a1 - a0) / 360f));
        var verts = new Vector3[n + 2];
        var tris = new int[n * 3];
        verts[0] = new Vector3(cx, y, cz);
        for (int i = 0; i <= n; i++)
        {
            float a = (a0 + (a1 - a0) * i / n) * Mathf.Deg2Rad;
            verts[i + 1] = new Vector3(cx - Mathf.Cos(a) * r, y, cz + Mathf.Sin(a) * r);
        }
        for (int i = 0; i < n; i++)
        {
            int k = i * 3;
            tris[k] = 0; tris[k + 1] = i + 1; tris[k + 2] = i + 2;
        }
        EmitMesh(name, verts, tris, mat);
    }

    // 水平扇环（外半径 rOut、内半径 rIn，法线朝上）
    private static void CreateArcRing(string name, float cx, float cz, float rOut, float rIn,
        float a0, float a1, float y, Material mat, int seg = 64)
    {
        cx = -cx;
        int n = Mathf.Max(2, Mathf.RoundToInt(seg * Mathf.Abs(a1 - a0) / 360f));
        var verts = new Vector3[(n + 1) * 2];
        var tris = new List<int>();
        for (int i = 0; i <= n; i++)
        {
            float a = (a0 + (a1 - a0) * i / n) * Mathf.Deg2Rad;
            float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            verts[i * 2]     = new Vector3(cx - ca * rOut, y, cz + sa * rOut);
            verts[i * 2 + 1] = new Vector3(cx - ca * rIn,  y, cz + sa * rIn);
        }
        for (int i = 0; i < n; i++)
        {
            int k = i * 2, j = (i + 1) * 2;
            tris.Add(k); tris.Add(j); tris.Add(k + 1);
            tris.Add(k + 1); tris.Add(j); tris.Add(j + 1);
        }
        EmitMesh(name, verts, tris.ToArray(), mat);
    }

    // 竖直圆弧柱壳（实体墙段：外弧面+内弧面+顶+底+两端封口），可按角度区间留门洞
    private static void CreateCylWall(string name, float cx, float cz, float rOut, float rIn,
        float yBase, float h, Material mat, float a0 = 0f, float a1 = 360f, int seg = 64)
    {
        cx = -cx;
        int n = Mathf.Max(2, Mathf.RoundToInt(seg * Mathf.Abs(a1 - a0) / 360f));
        float yTop = yBase + h;
        var verts = new List<Vector3>();
        var tris = new List<int>();
        for (int i = 0; i <= n; i++)
        {
            float a = (a0 + (a1 - a0) * i / n) * Mathf.Deg2Rad;
            float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
            verts.Add(new Vector3(cx - ca * rOut, yBase, cz + sa * rOut)); // 0 外底
            verts.Add(new Vector3(cx - ca * rOut, yTop,  cz + sa * rOut)); // 1 外顶
            verts.Add(new Vector3(cx - ca * rIn,  yBase, cz + sa * rIn));  // 2 内底
            verts.Add(new Vector3(cx - ca * rIn,  yTop,  cz + sa * rIn));  // 3 内顶
        }
        for (int i = 0; i < n; i++)
        {
            int A = i * 4, B = (i + 1) * 4;
            tris.Add(A + 0); tris.Add(B + 0); tris.Add(A + 1);
            tris.Add(A + 1); tris.Add(B + 0); tris.Add(B + 1);
            tris.Add(A + 2); tris.Add(A + 3); tris.Add(B + 2);
            tris.Add(A + 3); tris.Add(B + 3); tris.Add(B + 2);
            tris.Add(A + 1); tris.Add(B + 1); tris.Add(A + 3);
            tris.Add(A + 3); tris.Add(B + 1); tris.Add(B + 3);
            tris.Add(A + 0); tris.Add(A + 2); tris.Add(B + 0);
            tris.Add(A + 2); tris.Add(B + 2); tris.Add(B + 0);
        }
        int E = n * 4;
        tris.Add(0); tris.Add(1); tris.Add(2); tris.Add(1); tris.Add(3); tris.Add(2);
        tris.Add(E + 0); tris.Add(E + 2); tris.Add(E + 1); tris.Add(E + 1); tris.Add(E + 2); tris.Add(E + 3);
        EmitMesh(name, verts.ToArray(), tris.ToArray(), mat);
    }

    // 球冠穹顶（半径 r、升起 rise、底标高 yBase）；bothSides=true 时额外生成朝内的内表面，使馆内抬头也见封闭顶
    private static void CreateDome(string name, float cx, float cz, float r,
        float yBase, float rise, Material mat, int seg = 48, int rings = 8, bool bothSides = false)
    {
        cx = -cx;
        var verts = new List<Vector3>();
        var tris = new List<int>();
        for (int ri = 0; ri <= rings; ri++)
        {
            float t = (float)ri / rings;
            float rr = r * Mathf.Cos(t * Mathf.PI * 0.5f);
            float yy = yBase + rise * Mathf.Sin(t * Mathf.PI * 0.5f);
            for (int i = 0; i <= seg; i++)
            {
                float a = i * Mathf.PI * 2f / seg;
                verts.Add(new Vector3(cx - Mathf.Cos(a) * rr, yy, cz + Mathf.Sin(a) * rr));
            }
        }
        int stride = seg + 1;
        for (int ri = 0; ri < rings; ri++)
            for (int i = 0; i < seg; i++)
            {
                int A = ri * stride + i, B = A + 1, C = A + stride, D = C + 1;
                tris.Add(A); tris.Add(B); tris.Add(D);
                tris.Add(A); tris.Add(D); tris.Add(C);
            }
        if (bothSides)
        {
            int innerStart = verts.Count;
            for (int ri = 0; ri <= rings; ri++)
            {
                float t = (float)ri / rings;
                float rr = (r - 0.06f) * Mathf.Cos(t * Mathf.PI * 0.5f);
                float yy = yBase + (rise - 0.06f) * Mathf.Sin(t * Mathf.PI * 0.5f);
                for (int i = 0; i <= seg; i++)
                {
                    float a = i * Mathf.PI * 2f / seg;
                    verts.Add(new Vector3(cx - Mathf.Cos(a) * rr, yy, cz + Mathf.Sin(a) * rr));
                }
            }
            for (int ri = 0; ri < rings; ri++)
                for (int i = 0; i < seg; i++)
                {
                    int A = innerStart + ri * stride + i, B = A + 1, C = A + stride, D = C + 1;
                    tris.Add(A); tris.Add(D); tris.Add(B);
                    tris.Add(A); tris.Add(C); tris.Add(D);
                }
        }
        EmitMesh(name, verts.ToArray(), tris.ToArray(), mat);
    }

    private static void CreateRing(string name, float cx, float cz, float rx, float rz,
        float innerRatio, float y, Material mat, int seg = 64)
    {
        cx = -cx;
        var verts = new Vector3[seg * 2];
        var tris = new int[seg * 6];
        for (int i = 0; i < seg; i++)
        {
            float a = i * Mathf.PI * 2f / seg;
            verts[i * 2] = new Vector3(cx + Mathf.Cos(a) * rx, y, cz + Mathf.Sin(a) * rz);
            verts[i * 2 + 1] = new Vector3(cx + Mathf.Cos(a) * rx * innerRatio, y, cz + Mathf.Sin(a) * rz * innerRatio);
            int j = (i + 1) % seg;
            int k = i * 6;
            // 法线朝上绕序（否则从上方看被背面剔除，跑道/中圈不可见）
            tris[k] = i * 2; tris[k + 1] = i * 2 + 1; tris[k + 2] = j * 2;
            tris[k + 3] = i * 2 + 1; tris[k + 4] = j * 2 + 1; tris[k + 5] = j * 2;
        }
        var mesh = new Mesh { name = name };
        mesh.vertices = verts;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        var go = new GameObject(name);
        go.transform.SetParent(_root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
    }

    // 胶囊形（田径跑道形）轮廓：东西两端半圆 + 南北两条直道。halfS 为两半圆圆心半距，r 为半圆半径(=直道半宽)
    // 顶点沿俯视顺时针排列（与 CreateRing 一致，保证法线朝上）
    private static void CapsuleOutline(float cx, float cz, float halfS, float r, int arcSeg, int lineSeg,
        List<Vector2> pts)
    {
        pts.Clear();
        for (int i = 0; i < arcSeg; i++) // 东半圆 a: -π/2 -> π/2
        {
            float a = -Mathf.PI * 0.5f + Mathf.PI * i / arcSeg;
            pts.Add(new Vector2(cx + halfS + Mathf.Cos(a) * r, cz + Mathf.Sin(a) * r));
        }
        for (int i = 0; i < lineSeg; i++) // 南直道 z=+r, x: +halfS -> -halfS
        {
            float t = (float)i / lineSeg;
            pts.Add(new Vector2(cx + halfS - 2f * halfS * t, cz + r));
        }
        for (int i = 0; i < arcSeg; i++) // 西半圆 a: π/2 -> 3π/2
        {
            float a = Mathf.PI * 0.5f + Mathf.PI * i / arcSeg;
            pts.Add(new Vector2(cx - halfS + Mathf.Cos(a) * r, cz + Mathf.Sin(a) * r));
        }
        for (int i = 0; i < lineSeg; i++) // 北直道 z=-r, x: -halfS -> +halfS
        {
            float t = (float)i / lineSeg;
            pts.Add(new Vector2(cx - halfS + 2f * halfS * t, cz - r));
        }
    }

    // 胶囊形环带（跑道、分道线、内外沿）：外半径 rOut、内半径 rIn、直道圆心半距 halfS
    private static void CreateCapsuleRing(string name, float cx, float cz, float halfS,
        float rOut, float rIn, float y, Material mat, int arcSeg = 28, int lineSeg = 12)
    {
        cx = -cx;
        var op = new List<Vector2>();
        var ip = new List<Vector2>();
        CapsuleOutline(cx, cz, halfS, rOut, arcSeg, lineSeg, op);
        CapsuleOutline(cx, cz, halfS, rIn, arcSeg, lineSeg, ip);
        int n = op.Count;
        var verts = new Vector3[n * 2];
        var tris = new int[n * 6];
        for (int i = 0; i < n; i++)
        {
            verts[i * 2]     = new Vector3(op[i].x, y, op[i].y);
            verts[i * 2 + 1] = new Vector3(ip[i].x, y, ip[i].y);
            int j = (i + 1) % n;
            int k = i * 6;
            tris[k] = i * 2; tris[k + 1] = i * 2 + 1; tris[k + 2] = j * 2;
            tris[k + 3] = i * 2 + 1; tris[k + 4] = j * 2 + 1; tris[k + 5] = j * 2;
        }
        var mesh = new Mesh { name = name };
        mesh.vertices = verts;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        var go = new GameObject(name);
        go.transform.SetParent(_root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
    }

    // 实心胶囊填充（内圈浅绿缓冲底色）
    private static void CreateCapsuleDisk(string name, float cx, float cz, float halfS,
        float r, float y, Material mat, int arcSeg = 28, int lineSeg = 12)
    {
        cx = -cx;
        var op = new List<Vector2>();
        CapsuleOutline(cx, cz, halfS, r, arcSeg, lineSeg, op);
        int n = op.Count;
        var verts = new Vector3[n + 1];
        var tris = new int[n * 3];
        verts[0] = new Vector3(cx, y, cz);
        for (int i = 0; i < n; i++) verts[i + 1] = new Vector3(op[i].x, y, op[i].y);
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            int k = i * 3;
            tris[k] = 0; tris[k + 1] = j + 1; tris[k + 2] = i + 1; // 法线朝上
        }
        var mesh = new Mesh { name = name };
        mesh.vertices = verts;
        mesh.triangles = tris;
        mesh.RecalculateNormals();
        var go = new GameObject(name);
        go.transform.SetParent(_root, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = mat;
    }

    private static void Court(string name, float cx, float cz, float w, float d, string colorMat, bool basketball)
    {
        Box(name, cx, cz, w, d, 0.06f, M(colorMat), 0.03f);
        FieldRects.Add(new Rect(cx - w * 0.5f - 0.3f, cz - d * 0.5f - 0.3f, w + 0.6f, d + 0.6f));
        var lm = M("LineWhite");
        Box(name + "_边线N", cx, cz - d * 0.5f + 0.2f, w, 0.2f, 0.08f, lm, 0.07f);
        Box(name + "_边线S", cx, cz + d * 0.5f - 0.2f, w, 0.2f, 0.08f, lm, 0.07f);
        Box(name + "_边线W", cx - w * 0.5f + 0.2f, cz, 0.2f, d, 0.08f, lm, 0.07f);
        Box(name + "_边线E", cx + w * 0.5f - 0.2f, cz, 0.2f, d, 0.08f, lm, 0.07f);
        Box(name + "_中线", cx, cz, 0.18f, d, 0.08f, lm, 0.07f);
        if (basketball)
        {
            CreateRing(name + "_中圈", cx, cz, 1.8f, 1.8f, 0.9f, 0.09f, lm, 24);
            for (int s = -1; s <= 1; s += 2)
            {
                Box(name + "_篮板", cx + s * (w * 0.5f - 1.2f), cz, 0.12f, 3.2f, 0.08f, lm, 0.07f);
                var pole = Obj(name + "_篮架", new Vector3(cx + s * (w * 0.5f + 0.4f), 1.6f, cz), M("GateRed"), PrimitiveType.Cylinder);
                pole.transform.localScale = new Vector3(0.14f, 1.6f, 0.14f);
            }
        }
        else
        {
            Box(name + "_网", cx, cz, w * 0.55f, 0.12f, 1.1f, lm, 0.1f);
        }
    }

    // ===== 体育馆：圆环状圆形建筑（外观圆形玻璃幕墙鼓形 + 灰石浮雕基座 + 全封闭穹顶）=====
    // 从外到内：外圆墙（南门洞 + 西门洞）→ 圆形走廊 → 乒乓桌靠内环 5 台（西面，东西朝向）→ 内圆墙（南侧门洞，进门才是球场）
    //           → 中央球场（东西朝向篮球场 + 其东方 2 片东西朝向羽毛球场 + 北侧实心阶梯看台）
    private static void BuildGymnasium(float cx, float cz)
    {
        const float R = 19.0f;            // 外半径（放大一倍：南缘 -49、北缘 -87、西缘 15、东缘 53）
        const float wallT = 0.8f;         // 外墙厚
        const float Rin = R - wallT;      // 外墙内半径 18.2
        const float H = 16.0f;            // 玻璃幕墙顶高
        const float doorA0 = 80f, doorA1 = 100f;          // 外圆南门洞（logic 90=南，正对 Z=-46.5 人行道）
        const float westDoorA0 = 170f, westDoorA1 = 190f; // 外圆西门洞（logic 180=西，朝西开一个门）
        const float inDoorA0 = 80f, inDoorA1 = 100f;      // 内圆墙门洞（进走廊后由此门进中央球场）
        const float rInOut = 12.6f, rIn = 12.0f;          // 内圆墙（围住中央球场，厚 0.6）
        const float rPing = 14.6f;                        // 乒乓桌中心半径（靠近内环 rInOut=12.6，东西朝向长边 2.74 沿 X，最内角距内墙≈0.43m 不穿模）
        CheckRiver("体育馆", cx, cz, R + 1.2f);

        var stone = M("GymStone");
        var stoneDark = M("GymStoneDark");
        var glass = M("GymGlass");
        var steel = M("GymSteel");
        var roof = M("GymRoof");
        var wood = M("GymWood");
        var red = M("GymRed");
        var bad = M("GymBadminton");
        var pp = M("GymPingPong");
        var corr = M("GymCorridor");
        var bleacher = M("GymBleacher");
        var banner = M("GymBanner");
        var white = M("WallWhite");
        var line = M("LineWhite");
        var doorWood = M("LibDoorWood");
        var win = M("Window");

        // 圆形三级石阶基座（低调贴地，最外缘 R+0.8=19.8 → 南缘 -48.2，距人行道 -48 留 0.2m，不压）
        CreateArcDisk("体育馆_台阶3", cx, cz, R + 0.8f, 0f, 360f, 0.02f, M("LibStep"), 72);
        CreateArcDisk("体育馆_台阶2", cx, cz, R + 0.5f, 0f, 360f, 0.04f, M("LibStep"), 72);
        CreateArcDisk("体育馆_台阶1", cx, cz, R + 0.2f, 0f, 360f, 0.06f, M("LibStep"), 72);

        // ===== 圆形鼓形外墙（南门洞 80~100 + 西门洞 170~190，分两段实墙）=====
        float[][] wallSegs = new[] {
            new[] { doorA1, westDoorA0 },        // 100°→170°（南门洞与西门洞之间）
            new[] { westDoorA1, doorA0 + 360f }  // 190°→440°（西门洞绕北、东回到南门洞）
        };
        foreach (var seg in wallSegs)
        {
            float wa0 = seg[0], wa1 = seg[1];
            CreateCylWall("体育馆_外墙基座", cx, cz, R, Rin, 0.06f, 3.2f, stoneDark, wa0, wa1, 72); // 下部深玻璃/木格栅
            CreateCylWall("体育馆_灰石墙", cx, cz, R, Rin, 3.26f, 2.4f, stone, wa0, wa1, 72);        // 灰石立体浮雕带
            CreateCylWall("体育馆_玻璃幕墙", cx, cz, R, Rin + 0.04f, 5.66f, H - 5.66f, glass, wa0, wa1, 72); // 上部弧形玻璃幕墙
            // 幕墙竖向钢框（logic 每 8° 一根，rotY=90-a 使 w 沿切向）
            for (int a = (int)wa0; a <= (int)wa1; a += 8)
            {
                float rad = a * Mathf.Deg2Rad;
                float mx = cx + Mathf.Cos(rad) * (R + 0.03f);
                float mz = cz + Mathf.Sin(rad) * (R + 0.03f);
                Box("体育馆_幕墙竖框", mx, mz, 0.18f, 0.18f, H - 0.06f, steel, 0.06f, 90f - a);
            }
            // 幕墙横向钢环梁
            foreach (float hy in new[] { 5.66f, 10.8f, H - 0.2f })
                CreateCylWall("体育馆_幕墙横框_" + hy, cx, cz, R + 0.12f, R - 0.02f, hy, 0.20f, steel, wa0, wa1, 72);
            // 灰石立体浮雕小块（沿墙错落）
            for (int a = (int)wa0 + 3; a < (int)wa1; a += 5)
            {
                float rad = a * Mathf.Deg2Rad;
                float bx = cx + Mathf.Cos(rad) * (R + 0.08f);
                float bz = cz + Mathf.Sin(rad) * (R + 0.08f);
                for (int row = 0; row < 2; row++)
                    Box("体育馆_石块浮雕", bx, bz, 1.0f, 0.22f, 1.0f, stone, 3.30f + row * 1.15f, 90f - a);
            }
        }
        CreateCylWall("体育馆_门洞过梁", cx, cz, R, Rin, 5.66f, H - 5.66f, glass, doorA0, doorA1, 72);       // 南门洞上方玻璃过梁
        CreateCylWall("体育馆_西门过梁", cx, cz, R, Rin, 5.66f, H - 5.66f, glass, westDoorA0, westDoorA1, 72); // 西门洞上方玻璃过梁

        // 顶部檐口环 + 全封闭浅穹顶（双面）+ 内部钢桁架（放射主梁 + 同心环梁）
        CreateCylWall("体育馆_檐口", cx, cz, R + 0.35f, R - 0.2f, H, 0.45f, roof, 0f, 360f, 72);
        CreateDome("体育馆_穹顶", cx, cz, R + 0.15f, H + 0.4f, 4.5f, roof, 64, 10, true);
        for (int a = 0; a < 360; a += 15)
        {
            float rad = a * Mathf.Deg2Rad;
            float bx = cx + Mathf.Cos(rad) * (Rin * 0.5f);
            float bz = cz + Mathf.Sin(rad) * (Rin * 0.5f);
            Box("体育馆_桁架放射梁", bx, bz, Rin * 0.98f, 0.18f, 0.24f, steel, H - 0.35f, 180f - a);
        }
        foreach (float rr in new[] { 6.0f, 11.5f, 17.0f })
            CreateCylWall("体育馆_桁架环梁_" + rr, cx, cz, rr + 0.12f, rr - 0.12f, H - 0.42f, 0.22f, steel, 0f, 360f, 72);
        // 屋顶悬挂国旗与校旗
        for (int i = 0; i < 3; i++)
            Box("体育馆_悬挂旗", cx + (i - 1) * 2.4f, cz - 0.5f, 1.8f, 0.06f, 1.2f, i == 1 ? M("GateRed") : M("GymBanner"), H - 2.2f);

        // ===== 室内地面 =====
        // 外圈（走廊 + 乒乓环带）浅色水磨石；中央球场木地板
        CreateArcRing("体育馆_环形走廊地", cx, cz, Rin, rInOut, 0f, 360f, 0.07f, corr, 72);
        CreateArcDisk("体育馆_木地板", cx, cz, rIn, 0f, 360f, 0.07f, wood, 72);

        // ===== 乒乓球桌：只在体育馆西面（逻辑角 a≈180°）摆 5 台，靠近内环 rInOut=12.6，东西朝向（长边沿 X）=====
        CreateArcRing("体育馆_乒乓区红地", cx, cz, 16.2f, rInOut + 0.15f, 140f, 220f, 0.08f, red, 72);
        for (int a = 150; a <= 210; a += 15)
        {
            float rad = a * Mathf.Deg2Rad;
            float tx = cx + Mathf.Cos(rad) * rPing;
            float tz = cz + Mathf.Sin(rad) * rPing;
            // 东西朝向：桌面长边 2.74 沿 X、短边 1.525 沿 Z；球网沿 Z 横跨把桌面分成东西两半
            Box("体育馆_乒乓桌", tx, tz, 2.74f, 1.525f, 0.07f, pp, 0.75f);
            Box("体育馆_乒乓网", tx, tz, 0.04f, 1.55f, 0.16f, line, 0.82f);
            for (int side = -1; side <= 1; side += 2)
                Box("体育馆_乒乓桌腿", tx + side * 1.0f, tz, 0.12f, 1.4f, 0.72f, steel, 0.09f);
            BuildingColliders.Add(new Vector4(-tx, tz, 0.9f, 0.9f));
        }

        // ===== 内圆墙：围住中央球场，南侧开一道门（走廊有个门进去才是球场）=====
        float ia0 = inDoorA1, ia1 = inDoorA0 + 360f;
        CreateCylWall("体育馆_内圆墙", cx, cz, rInOut, rIn, 0.09f, 4.2f, white, ia0, ia1, 72);
        CreateCylWall("体育馆_内圆门过梁", cx, cz, rInOut, rIn, 2.4f, 1.8f, white, inDoorA0, inDoorA1, 72);
        Box("体育馆_内圆门框W", cx + Mathf.Cos(inDoorA0 * Mathf.Deg2Rad) * (rInOut + 0.05f),
            cz + Mathf.Sin(inDoorA0 * Mathf.Deg2Rad) * (rInOut + 0.05f), 0.26f, 0.18f, 2.4f, doorWood, 0.09f, 90f - inDoorA0);
        Box("体育馆_内圆门框E", cx + Mathf.Cos(inDoorA1 * Mathf.Deg2Rad) * (rInOut + 0.05f),
            cz + Mathf.Sin(inDoorA1 * Mathf.Deg2Rad) * (rInOut + 0.05f), 0.26f, 0.18f, 2.4f, doorWood, 0.09f, 90f - inDoorA1);
        // 内圆墙装饰窗
        foreach (float aw in new[] { 135f, 160f, 200f, 225f, 315f, 45f })
        {
            float rad = aw * Mathf.Deg2Rad;
            float wx = cx + Mathf.Cos(rad) * (rInOut + 0.06f);
            float wz = cz + Mathf.Sin(rad) * (rInOut + 0.06f);
            Box("体育馆_内圆窗", wx, wz, 1.2f, 0.08f, 1.0f, win, 1.8f, 90f - aw);
        }

        // ===== 中央球场：篮球场（放大，东西朝向，偏西）=====
        float courtX = cx - 2.5f, courtZ = cz;
        float bw = 12.0f, bd = 7.2f; // 放大：长边 bw 沿 X（东西），短边 bd 沿 Z（南北）；X∈[cx-8.5,cx+3.5]
        Box("体育馆_篮球场边线N", courtX, courtZ - bd * 0.5f, bw, 0.16f, 0.04f, line, 0.10f);
        Box("体育馆_篮球场边线S", courtX, courtZ + bd * 0.5f, bw, 0.16f, 0.04f, line, 0.10f);
        Box("体育馆_篮球场边线W", courtX - bw * 0.5f, courtZ, 0.16f, bd, 0.04f, line, 0.10f);
        Box("体育馆_篮球场边线E", courtX + bw * 0.5f, courtZ, 0.16f, bd, 0.04f, line, 0.10f);
        Box("体育馆_篮球场中线", courtX, courtZ, 0.14f, bd, 0.04f, line, 0.10f); // 中线南北向，垂直长轴
        CreateRing("体育馆_篮球场中圈", courtX, courtZ, 1.6f, 1.6f, 1.1f, 0.11f, line, 24);
        for (int s = -1; s <= 1; s += 2)
        {
            Box("体育馆_篮板", courtX + s * (bw * 0.5f - 0.7f), courtZ, 0.10f, 1.8f, 0.05f, line, 0.11f);
            var pole = Obj("体育馆_篮架", new Vector3(courtX + s * (bw * 0.5f + 0.2f), 1.55f, courtZ), M("GateRed"), PrimitiveType.Cylinder);
            pole.transform.localScale = new Vector3(0.14f, 1.55f, 0.14f);
        }

        // ===== 中央球场：2 片羽毛球场（缩小，篮球场东方，东西朝向，绿胶 + 白线 + 球网）=====
        for (int c = -1; c <= 1; c += 2)
        {
            float fz = cz + c * 2.0f;
            float fx = cx + 7.0f;
            float fw = 6.0f, fd = 3.0f; // 缩小：长边 fw 沿 X（东西朝向）；X∈[cx+4,cx+10]
            Box("体育馆_羽毛球地胶", fx, fz, fw, fd, 0.04f, bad, 0.08f);
            Box("体育馆_羽毛球边线N", fx, fz - fd * 0.5f, fw, 0.10f, 0.04f, line, 0.10f);
            Box("体育馆_羽毛球边线S", fx, fz + fd * 0.5f, fw, 0.10f, 0.04f, line, 0.10f);
            Box("体育馆_羽毛球边线W", fx - fw * 0.5f, fz, 0.10f, fd, 0.04f, line, 0.10f);
            Box("体育馆_羽毛球边线E", fx + fw * 0.5f, fz, 0.10f, fd, 0.04f, line, 0.10f);
            Box("体育馆_羽毛球网", fx, fz, 0.05f, fd + 0.2f, 1.1f, line, 0.12f); // 网沿 Z 跨宽，垂直东西长轴
            for (int s = -1; s <= 1; s += 2)
                Box("体育馆_羽毛球网柱", fx, fz + s * (fd * 0.5f + 0.1f), 0.08f, 0.08f, 1.2f, M("GateGold"), 0.10f);
        }

        // 看台：中央球场北侧实心弧形阶梯（4 级，从地面实心填至各级顶面，径向无缝不穿模、可逐级走上）+ 红色横幅
        const float blR0 = 9.3f, blStepW = 0.55f, blRise = 0.35f;
        const int blRows = 4;
        for (int row = 0; row < blRows; row++)
        {
            float rInRow = blR0 + row * blStepW;
            float rOutRow = rInRow + blStepW;
            float top = (row + 1) * blRise;
            CreateCylWall("体育馆_看台_" + row, cx, cz, rOutRow, rInRow, 0.0f, top, bleacher, 245f, 295f, 72);
        }
        CreateCylWall("体育馆_看台横幅", cx, cz, 11.90f, 11.85f, 3.6f, 0.9f, banner, 243f, 297f, 72);
        GymBleacherZone = new Vector4(cx, cz, blR0, blStepW);
        GymBleacherRise = blRise;
        GymBleacherRows = blRows;

        // 体育馆语音导览触发点：南门洞进门后圆形走廊正中一个小的白色圆点，站上去自动播报体育馆介绍
        // 逻辑 (cx, cz+15.4) = (34,-52.6) → 世界 (-34,-52.6)，与 CampusWalkthrough.gymGuideCenter 一致
        // 走廊地面高 0.07，圆点紧贴地面；位于走廊 r=15.4（内圆墙 12.6 与外墙内缘 18.2 之间），不压门洞通道
        float gymDotX = cx, gymDotZ = cz + 15.4f;
        var gymDot = Obj("体育馆_语音导览圆点", new Vector3(gymDotX, 0.12f, gymDotZ), M("AudioDot"), PrimitiveType.Cylinder);
        gymDot.transform.localScale = new Vector3(1.4f, 0.06f, 1.4f);
        CreateRing("体育馆_语音导览圆点外圈", gymDotX, gymDotZ, 0.95f, 0.95f, 0.86f, 0.115f, M("AudioDot"), 36);

        // ===== 碰撞：外墙分段圆弧（南门洞、西门洞留空）+ 内圆墙分段圆弧（内门洞留空）=====
        for (int a = 0; a < 360; a += 5)
        {
            if (a >= doorA0 - 4 && a <= doorA1 + 4) continue;           // 外南门通道
            if (a >= westDoorA0 - 4 && a <= westDoorA1 + 4) continue;   // 外西门通道
            float rad = a * Mathf.Deg2Rad;
            float wx = cx + Mathf.Cos(rad) * (R - wallT * 0.5f);
            float wz = cz + Mathf.Sin(rad) * (R - wallT * 0.5f);
            BuildingColliders.Add(new Vector4(-wx, wz, 0.95f, 0.95f));
        }
        for (int a = (int)ia0; a <= (int)ia1; a += 6)
        {
            if (a > inDoorA0 - 4 && a < inDoorA1 + 4) continue; // 内圆门洞通行
            float rad = a * Mathf.Deg2Rad;
            float wx = cx + Mathf.Cos(rad) * ((rInOut + rIn) * 0.5f);
            float wz = cz + Mathf.Sin(rad) * ((rInOut + rIn) * 0.5f);
            BuildingColliders.Add(new Vector4(-wx, wz, 0.72f, 0.72f));
        }

        ExcludeCircle(cx, cz, R + 1.4f);
        BuildingRects.Add(new Rect(cx - R, cz - R, R * 2f, R * 2f));
    }

    // 东西向桥：桥面沿 X 跨河，栏杆沿桥面两侧（南北）延伸；登记栏杆碰撞与桥面通行区，防止漫游穿过扶手
    private static void Bridge(string name, float cx, float cz, float w, float d)
    {
        Box(name + "_桥面", cx, cz, w, d, 0.6f, M("Road"), 0.08f);
        float railZ = d * 0.5f - 0.2f;
        Box(name + "_栏1", cx, cz - railZ, w, 0.3f, 1.1f, M("Fence"), 0.6f);
        Box(name + "_栏2", cx, cz + railZ, w, 0.3f, 1.1f, M("Fence"), 0.6f);
        // 扶手碰撞盒（世界坐标，Obj 对 X 取反）
        BuildingColliders.Add(new Vector4(-cx, cz - railZ, w * 0.5f, 0.15f));
        BuildingColliders.Add(new Vector4(-cx, cz + railZ, w * 0.5f, 0.15f));
        // 桥面可通行区（与扶手内侧对齐）
        BridgeRects.Add(new Vector4(-cx, cz, w * 0.5f, d * 0.5f - 0.35f));
        Exclude(cx, cz, w + 2f, d + 2f); // 桥头不生树，避免树穿扶手
    }

    // 南北向桥：桥面沿 Z 跨河，栏杆沿桥面两侧（东西）延伸（用于操场—体育馆之间的东西向河道）
    private static void BridgeNS(string name, float cx, float cz, float w, float d)
    {
        Box(name + "_桥面", cx, cz, w, d, 0.6f, M("Road"), 0.08f);
        float railX = w * 0.5f - 0.2f;
        Box(name + "_栏1", cx - railX, cz, 0.3f, d, 1.1f, M("Fence"), 0.6f);
        Box(name + "_栏2", cx + railX, cz, 0.3f, d, 1.1f, M("Fence"), 0.6f);
        // 扶手碰撞盒（世界坐标，Obj 对 X 取反）
        BuildingColliders.Add(new Vector4(-(cx - railX), cz, 0.15f, d * 0.5f));
        BuildingColliders.Add(new Vector4(-(cx + railX), cz, 0.15f, d * 0.5f));
        // 桥面可通行区（与扶手内侧对齐）
        BridgeRects.Add(new Vector4(-cx, cz, w * 0.5f - 0.35f, d * 0.5f));
        Exclude(cx, cz, w + 2f, d + 2f);
    }

    private static void Gate(string name, float cx, float cz, bool horizontal)
    {
        float off = 4.2f;
        if (horizontal)
        {
            Box(name + "_柱1", cx - off, cz, 1.5f, 1.5f, 6.5f, M("GateRed"));
            Box(name + "_柱2", cx + off, cz, 1.5f, 1.5f, 6.5f, M("GateRed"));
            Box(name + "_横梁", cx, cz, 10f, 1.4f, 1.5f, M("GateRed"), 5f);
            Box(name + "_牌匾", cx, cz, 5.2f, 1.6f, 1.2f, M("GateGold"), 5.1f);
            // 门柱为实体不可穿模，门洞保持畅通
            BuildingColliders.Add(new Vector4(-(cx - off), cz, 0.75f, 0.75f));
            BuildingColliders.Add(new Vector4(-(cx + off), cz, 0.75f, 0.75f));
        }
        else
        {
            Box(name + "_柱1", cx, cz - off, 1.5f, 1.5f, 6.5f, M("GateRed"));
            Box(name + "_柱2", cx, cz + off, 1.5f, 1.5f, 6.5f, M("GateRed"));
            Box(name + "_横梁", cx, cz, 1.4f, 10f, 1.5f, M("GateRed"), 5f);
            Box(name + "_牌匾", cx, cz, 1.6f, 5.2f, 1.2f, M("GateGold"), 5.1f);
            BuildingColliders.Add(new Vector4(-cx, cz - off, 0.75f, 0.75f));
            BuildingColliders.Add(new Vector4(-cx, cz + off, 0.75f, 0.75f));
        }
    }

    // 按真实照片建模西门：青灰石砖三孔门楼（中门大、两侧小），中央金字牌匾、两侧浮雕、门前广场与白色护栏
    private static void WestGate(float cx, float cz)
    {
        var stone = M("GateStone");
        var dark = M("GateStoneDark");
        var relief = M("GateRelief");
        var rail = M("GateRail");
        float thick = 4.0f;      // 门楼厚度（沿 X）
        float front = cx - thick * 0.5f; // 朝校外（逻辑 -X，镜像后为世界 +X）的外立面

        // 四道墙垛：中门洞 Z∈[cz-4.5,cz+4.5] 宽9，两侧小门洞各宽4.5
        Box("西门_南端墙", cx, cz - 14.5f, thick, 3f, 10.5f, stone);
        Box("西门_南中墙", cx, cz - 6.5f, thick, 4f, 10.5f, stone);
        Box("西门_北中墙", cx, cz + 6.5f, thick, 4f, 10.5f, stone);
        Box("西门_北端墙", cx, cz + 14.5f, thick, 3f, 10.5f, stone);

        // 门洞上方通长上横梁 + 顶压顶
        Box("西门_上横梁", cx, cz, thick, 32f, 4f, stone, 6.5f);
        Box("西门_压顶", cx, cz, thick + 0.6f, 32.6f, 0.4f, dark, 10.5f);
        // 两侧小门洞过梁（小门较矮）
        Box("西门_南小门过梁", cx, cz - 10.75f, thick, 4.5f, 1.3f, stone, 5.2f);
        Box("西门_北小门过梁", cx, cz + 10.75f, thick, 4.5f, 1.3f, stone, 5.2f);
        // 中门洞深色门楣线
        Box("西门_中门楣", front - 0.05f, cz, 0.12f, 9f, 0.3f, dark, 6.5f);

        // 中央校名牌匾（深底金框 + 金色 SDF 校名「浙大宁波理工学院」，任意缩放清晰、不镜像）
        Box("西门_牌匾框", front - 0.1f, cz, 0.28f, 13.2f, 2.1f, M("GateGold"), 7.7f);
        Box("西门_牌匾底", front - 0.28f, cz, 0.1f, 12.6f, 1.7f, dark, 7.9f);
        var nameGo = new GameObject("西门_校名文字");
        nameGo.transform.SetParent(_root, false);
        // 逻辑 front-0.38 镜像后为世界 -(front-0.38)，位于深底外表面朝向出生点(+X)
        nameGo.transform.position = new Vector3(-(front - 0.38f), 8.75f, cz);
        nameGo.transform.rotation = Quaternion.Euler(0f, -90f, 0f); // TMP 默认面朝 -Z，绕Y -90° 后正面朝世界+X、文字左→右沿+Z，不镜像
        var tmp = nameGo.AddComponent<TextMeshPro>();
        tmp.text = "浙大宁波理工学院";
        var sdf = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(TmpFontPath);
        if (sdf != null) tmp.font = sdf;
        tmp.fontSize = 36f;
        tmp.color = new Color(0.96f, 0.80f, 0.36f, 1f); // 金色校名
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.ForceMeshUpdate();
        var pv = tmp.GetPreferredValues();
        float sc = Mathf.Min(12.0f / Mathf.Max(0.01f, pv.x), 1.55f / Mathf.Max(0.01f, pv.y));
        nameGo.transform.localScale = Vector3.one * sc;
        // 牌匾两侧小窗
        for (int s = -1; s <= 1; s += 2)
            Box("西门_侧窗" + s, front - 0.1f, cz + s * 9.5f, 0.16f, 2.4f, 1.0f, M("Glass"), 8.0f);

        // 两端墙面大型浮雕 + 装饰线
        for (int s = -1; s <= 1; s += 2)
        {
            float rz = cz + s * 14.5f;
            Box("西门_浮雕" + s, front - 0.12f, rz, 0.24f, 2.6f, 5.6f, relief, 2.0f);
            Box("西门_浮雕内框" + s, front - 0.26f, rz, 0.08f, 2.1f, 5.0f, dark, 2.3f);
            Box("西门_浮雕芯" + s, front - 0.32f, rz, 0.08f, 1.6f, 4.4f, relief, 2.6f);
        }

        // 门前石板广场（朝校外延伸 30 米，覆盖出生点）
        Box("西门_前广场", cx - 15f, cz, 30f, 40f, 0.08f, M("Plaza"), 0.02f);
        Exclude(cx - 15f, cz, 30f, 40f); // 树木避开门前广场，保持门洞通透

        // 两侧白色护栏（沿 X 向门外延伸，止于门楼外表面之前，绝不插入门楼墙垛；
        // 对齐两道中墙 Z=cz±6.5，让中门与两侧小门洞全部通透、不被栏杆遮挡穿模）
        float railEnd = cx - thick * 0.5f - 0.25f; // 门楼外表面(cx-2)再向外退 0.25m
        float railStart = cx - 15f;
        float railLen = railEnd - railStart;
        float railMid = (railStart + railEnd) * 0.5f;
        for (int s = -1; s <= 1; s += 2)
        {
            float hz = cz + s * 6.5f;
            Box("西门_护栏上杆" + s, railMid, hz, railLen, 0.14f, 0.14f, rail, 1.05f);
            Box("西门_护栏下杆" + s, railMid, hz, railLen, 0.12f, 0.12f, rail, 0.45f);
            int posts = 7;
            for (int p = 0; p < posts; p++)
                Box("西门_护栏柱" + s + "_" + p,
                    railEnd - 0.3f - p * (railLen - 0.6f) / (posts - 1), hz, 0.14f, 0.14f, 1.15f, rail);
        }
        // 移除原中门洞前两侧隔离柱：与门前白色护栏交叉穿模，护栏已承担引导与隔离作用，门前保持通透

        // 登记墙垛占地与碰撞盒，避免石板主路压到门楼实体、漫游时穿墙（中门洞 Z=cz 保持畅通）
        BuildingRects.Add(new Rect(cx - thick * 0.5f, cz - 16f, thick, 6.5f));
        BuildingRects.Add(new Rect(cx - thick * 0.5f, cz - 8.5f, thick, 4f));
        BuildingRects.Add(new Rect(cx - thick * 0.5f, cz + 4.5f, thick, 4f));
        BuildingRects.Add(new Rect(cx - thick * 0.5f, cz + 13f, thick, 3f));
        BuildingColliders.Add(new Vector4(-cx, cz - 14.5f, thick * 0.5f, 1.5f));
        BuildingColliders.Add(new Vector4(-cx, cz - 6.5f, thick * 0.5f, 2f));
        BuildingColliders.Add(new Vector4(-cx, cz + 6.5f, thick * 0.5f, 2f));
        BuildingColliders.Add(new Vector4(-cx, cz + 14.5f, thick * 0.5f, 1.5f));
    }

    // 校园外围整体实体围墙（模拟真实学校）：沿矩形四边布置，自动跳过校门开口与河道
    private static void BuildFence()
    {
        // 围墙线（逻辑坐标）：西 -103（西门）、东 121（东门）、北 -96（整体后推，给放大一倍的体育馆让出空间）、南 84（南门）
        float west = -103f, east = 121f, north = -96f, south = 84f;
        // 四门开口范围（沿围栏方向的坐标区间）
        // 西门门楼实体 Z∈[-10,22]，围墙精确止于门楼两端；河流西北入口缺口 Z∈[-52,-44] 精确裁切，
        // 与门洞式围墙两端墙墩严丝合缝、不再留断口（skipRiver=false 避免按河道距离跳过端部墙段）
        FenceLine("围墙_西", west, north, south, false, -10f, 22f, -52f, -44f, false);
        FenceLine("围墙_东", east, north, south, false, 32f, 44f);    // 东门 Z∈[32,44]
        FenceLine("围墙_北", north, west, east, true, 57f, 71f, -75.5f, -61.5f); // 北门 X∈[57,71]（东移后 64）+ 红楼西新北门 X∈[-75.5,-61.5]（中心 -68.5，再西移15m）
        FenceLine("围墙_南", south, west, east, true, 61f, 75f);      // 南门 X∈[61,75]（68）
        // 河流南出口门洞式围墙：左右墙墩 + 顶部横梁三面围合，下方净空供河流出入
        // 缺口 X[47,59]，水体 X[47.5,54.5]；墙墩贴住两侧实墙端且不压水体，净空 2.6m
        {
            float gz = south;
            var wm = M("WallFence");
            var cm = M("Fence");
            const float wh = 3.8f, thick = 0.8f, pierW = 1.4f, clearH = 2.6f;
            float lx = 46.3f, rx = 58.3f;                 // 左/右墙墩中心（逻辑 X）
            float beamX = (lx + rx) * 0.5f, beamW = rx - lx + pierW;
            // 左墙墩（接西段实墙端 X=47）
            Box("河口围墙_左墩", lx, gz, pierW, thick, wh, wm);
            Box("河口围墙_左墩帽", lx, gz, pierW + 0.2f, thick + 0.2f, 0.22f, cm, wh);
            // 右墙墩（接南门西实墙端 X=59）
            Box("河口围墙_右墩", rx, gz, pierW, thick, wh, wm);
            Box("河口围墙_右墩帽", rx, gz, pierW + 0.2f, thick + 0.2f, 0.22f, cm, wh);
            // 顶部横梁（三面围合之"顶"，下方留空供河流出入）
            Box("河口围墙_顶梁", beamX, gz, beamW, thick, wh - clearH, wm, clearH);
            Box("河口围墙_顶梁压顶", beamX, gz, beamW + 0.2f, thick + 0.18f, 0.18f, cm, wh);
            // 登记墙墩碰撞（顶梁在 2.6m 以上，不挡地面通行）
            BuildingColliders.Add(new Vector4(-lx, gz, pierW * 0.5f, thick * 0.5f));
            BuildingColliders.Add(new Vector4(-rx, gz, pierW * 0.5f, thick * 0.5f));
        }
        // 河流西北入口门洞式围墙（西围墙 X=-103，西围墙显式缺口 Z∈[-52,-44]，水体 Z≈[-51.5,-44.5]）
        // 北/南墙墩贴住两侧实墙端、顶部横梁三面围合，下方净空 2.6m 供河流出入；两侧无断口
        {
            float gx = west;
            var wm = M("WallFence");
            var cm = M("Fence");
            const float wh = 3.8f, thick = 0.8f, pierW = 1.4f, clearH = 2.6f;
            float nz = -52.7f, sz = -43.3f;                // 北/南墙墩中心（逻辑 Z），内缘贴缺口两端 -52 / -44，外缘接两侧实墙端
            float beamZ = (nz + sz) * 0.5f, beamD = sz - nz + pierW;
            // 北墙墩（接西围墙 Z=-50 实墙端）
            Box("河口西入口_北墩", gx, nz, thick, pierW, wh, wm);
            Box("河口西入口_北墩帽", gx, nz, thick + 0.2f, pierW + 0.2f, 0.22f, cm, wh);
            // 南墙墩（接西围墙 Z=-44 实墙端）
            Box("河口西入口_南墩", gx, sz, thick, pierW, wh, wm);
            Box("河口西入口_南墩帽", gx, sz, thick + 0.2f, pierW + 0.2f, 0.22f, cm, wh);
            // 顶部横梁（三面围合之"顶"，下方留空供河流出入）
            Box("河口西入口_顶梁", gx, beamZ, thick, beamD, wh - clearH, wm, clearH);
            Box("河口西入口_顶梁压顶", gx, beamZ, thick + 0.18f, beamD + 0.2f, 0.18f, cm, wh);
            // 登记墙墩碰撞（顶梁在 2.6m 以上，不挡地面通行）
            BuildingColliders.Add(new Vector4(-gx, nz, thick * 0.5f, pierW * 0.5f));
            BuildingColliders.Add(new Vector4(-gx, sz, thick * 0.5f, pierW * 0.5f));
        }
        Debug.Log("[CampusSceneBuilder] 校园外围实体围墙已生成");
    }

    // ---------- 蓝色校园指示牌：立柱 + 若干指向著名建筑的箭头牌（世界坐标直建，避免镜像）----------
    private static GameObject WorldBox(string name, Vector3 center, Vector3 size, float rotY, Material mat)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(_root, false);
        go.transform.position = center;
        go.transform.localScale = size;
        go.transform.rotation = Quaternion.Euler(0f, rotY, 0f);
        var r = go.GetComponent<Renderer>();
        if (mat != null) r.sharedMaterial = mat;
        var col = go.GetComponent<Collider>();
        if (col != null) UnityEngine.Object.DestroyImmediate(col);
        return go;
    }

    private class SignSpec
    {
        public string Name;
        public float Lx, Lz;
        public string[] Labels;
        public float[] Tx, Tz;
    }

    /// <summary>单块指向箭头牌：从立柱沿主轴指向目标建筑，双面白字；idx 决定高度层</summary>
    private static void SignArrow(string name, Vector3 poleWorld, float lx, float lz,
        float tx, float tz, int idx, string label)
    {
        float ux = lx - tx, uz = tz - lz; // 目标世界(-tx,tz) 与 立柱世界(-lx,lz) 的方向差
        float mag = Mathf.Sqrt(ux * ux + uz * uz);
        if (mag < 0.01f) return;
        ux /= mag; uz /= mag;
        // 吸附到主轴（东西/南北），保证箭头牌水平、文字不镜像
        if (Mathf.Abs(ux) >= Mathf.Abs(uz)) { ux = ux >= 0f ? 1f : -1f; uz = 0f; }
        else { ux = 0f; uz = uz >= 0f ? 1f : -1f; }
        float rotY = Mathf.Atan2(-uz, ux) * Mathf.Rad2Deg;
        Vector3 u = new Vector3(ux, 0f, uz);      // 牌长轴（指向目标）
        Vector3 v = new Vector3(-uz, 0f, ux);     // 牌面垂直方向
        const float L = 2.3f, H = 0.46f, T = 0.12f;
        float y = 1.62f + idx * 0.52f + H * 0.5f;
        Vector3 basePt = poleWorld + u * 0.12f;
        Vector3 center = basePt + u * (L * 0.5f);
        center.y = y;
        var blue = M("SignBlue"); var white = M("SignWhite");
        // 牌身 + 白色上下描边
        WorldBox(name + "_牌", center, new Vector3(L, H, T), rotY, blue);
        WorldBox(name + "_边", center, new Vector3(L, 0.05f, T + 0.02f), rotY, white);
        // 箭头尖（两翼收拢到尖端）
        Vector3 tip = basePt + u * (L + 0.40f); tip.y = y;
        Vector3 a1 = basePt + u * L + v * (H * 0.46f); a1.y = y;
        Vector3 a2 = basePt + u * L - v * (H * 0.46f); a2.y = y;
        foreach (var a in new[] { a1, a2 })
        {
            Vector3 d = tip - a;
            float len = d.magnitude;
            float ang = Mathf.Atan2(-d.z, d.x) * Mathf.Rad2Deg;
            WorldBox(name + "_翼", (a + tip) * 0.5f, new Vector3(len, H, T), ang, blue);
        }
        // 双面白字（贴在牌身两侧外表面，文字沿牌长轴、不镜像）
        Vector3 cText = new Vector3(center.x, center.y, center.z);
        HallText(name + "_字A", label, cText - v * (T * 0.5f + 0.02f), new Vector3(0f, rotY, 0f),
            new Color(1f, 1f, 1f), 2.0f, 0.34f, 20f);
        HallText(name + "_字B", label, cText + v * (T * 0.5f + 0.02f), new Vector3(0f, rotY + 180f, 0f),
            new Color(1f, 1f, 1f), 2.0f, 0.34f, 20f);
    }

    /// <summary>5 个蓝色指示牌分布校园各处，指向图书馆 / 体育馆 / 北田径场 / 校史馆 / 西门等著名建筑</summary>
    private static void BuildBlueSigns()
    {
        var poleMat = M("SignBlueDark");
        var blue = M("SignBlue");
        var signs = new[]
        {
            new SignSpec { Name="指示牌_西门入口", Lx=-96f, Lz=11f,
                Labels=new[]{"图书馆","北田径场","体育馆"}, Tx=new[]{6f,14f,34f}, Tz=new[]{14f,-14f,-68f} },
            new SignSpec { Name="指示牌_操场西", Lx=-20f, Lz=-6f,
                Labels=new[]{"体育馆","图书馆","西门"}, Tx=new[]{34f,6f,-103f}, Tz=new[]{-68f,14f,6f} },
            new SignSpec { Name="指示牌_体育馆南", Lx=22f, Lz=-46.5f,
                Labels=new[]{"体育馆","图书馆","北田径场"}, Tx=new[]{34f,6f,14f}, Tz=new[]{-68f,14f,-14f} },
            new SignSpec { Name="指示牌_东门内", Lx=110f, Lz=41f,
                Labels=new[]{"图书馆","体育馆","校史馆"}, Tx=new[]{6f,34f,12.5f}, Tz=new[]{14f,-68f,4.5f} },
            new SignSpec { Name="指示牌_图书馆南", Lx=6f, Lz=32f,
                Labels=new[]{"图书馆","体育馆","校史馆"}, Tx=new[]{6f,34f,12.5f}, Tz=new[]{14f,-68f,4.5f} },
        };
        foreach (var s in signs)
        {
            Vector3 poleWorld = new Vector3(-s.Lx, 0f, s.Lz);
            var pole = Obj(s.Name + "_立柱", new Vector3(s.Lx, 1.8f, s.Lz), poleMat, PrimitiveType.Cylinder);
            pole.transform.localScale = new Vector3(0.20f, 3.6f, 0.20f);
            Box(s.Name + "_底座", s.Lx, s.Lz, 0.9f, 0.9f, 0.28f, poleMat, 0f);
            var cap = Obj(s.Name + "_顶帽", new Vector3(s.Lx, 3.66f, s.Lz), blue, PrimitiveType.Sphere);
            cap.transform.localScale = new Vector3(0.34f, 0.24f, 0.34f);
            for (int i = 0; i < s.Labels.Length; i++)
                SignArrow(s.Name + "_" + s.Labels[i], poleWorld, s.Lx, s.Lz, s.Tx[i], s.Tz[i], i, s.Labels[i]);
            BuildingColliders.Add(new Vector4(-s.Lx, s.Lz, 0.25f, 0.25f));
            ExcludeCircle(s.Lx, s.Lz, 2.0f);
        }
        Debug.Log("[CampusSceneBuilder] 5 个蓝色指示牌已生成");
    }

    private static void FenceLine(string name, float fixedCoord, float from, float to,
        bool alongX, float gapMin, float gapMax, float gap2Min = 1e9f, float gap2Max = 1e9f,
        bool skipRiver = true)
    {
        const float seg = 6f;
        var wallMat = M("WallFence");
        var capMat = M("Fence");
        const float wallH = 3.8f, wallT = 0.6f;    // 实体墙增高至 3.8m、厚 0.6m（真实学校围墙）
        const float pierH = 4.4f, pierT = 1.0f;    // 每隔一段的方形垛柱
        // 先按校门开口精确裁切出连续实墙区间，使围墙端点严丝合缝贴住门楼/门柱，不留缺口
        var solid = new List<Vector2> { new Vector2(from, to) };
        float[] gaps = { gapMin, gapMax, gap2Min, gap2Max };
        for (int gi = 0; gi < 4; gi += 2)
        {
            float g0 = gaps[gi], g1 = gaps[gi + 1];
            if (g1 <= g0) continue;
            var next = new List<Vector2>();
            foreach (var s in solid)
            {
                if (g1 <= s.x || g0 >= s.y) { next.Add(s); continue; }
                if (g0 > s.x) next.Add(new Vector2(s.x, g0));
                if (g1 < s.y) next.Add(new Vector2(g1, s.y));
            }
            solid = next;
        }
        int idx = 0;
        foreach (var s in solid)
        {
            for (float t = s.x; t < s.y - 0.01f; t += seg)
            {
                float end = Mathf.Min(t + seg, s.y);
                float len = end - t;
                float mid = (t + end) * 0.5f;
                float rx = alongX ? mid : fixedCoord;
                float rz = alongX ? fixedCoord : mid;
                if (skipRiver && DistToRiver(rx, rz) < RiverWidth * 0.5f + 1.5f) continue; // 河道处留空（显式裁缺口时关闭，避免端部墙段被跳过）
                // 实体墙身
                Box(name + "_墙" + idx, rx, rz,
                    alongX ? len : wallT, alongX ? wallT : len, wallH, wallMat);
                // 墙顶深灰压顶
                Box(name + "_压顶" + idx, rx, rz,
                    alongX ? len : wallT + 0.18f, alongX ? wallT + 0.18f : len, 0.18f, capMat, wallH);
                // 垛柱中心内移半个柱宽，完全落在实墙段内、不侵入门洞
                float p = t + pierT * 0.5f;
                float px = alongX ? p : fixedCoord, pz = alongX ? fixedCoord : p;
                Box(name + "_垛" + idx, px, pz, pierT, pierT, pierH, wallMat);
                Box(name + "_垛帽" + idx, px, pz, pierT + 0.2f, pierT + 0.2f, 0.22f, capMat, pierH);
                // 登记世界坐标碰撞盒（Obj 对 X 取反），漫游时不可穿墙
                BuildingColliders.Add(new Vector4(-rx, rz,
                    (alongX ? len : wallT) * 0.5f, (alongX ? wallT : len) * 0.5f));
                BuildingColliders.Add(new Vector4(-px, pz, pierT * 0.5f, pierT * 0.5f));
                idx++;
            }
        }
    }

    // 球场铁艺围栏：立柱 + 上下横杆 + 竖栅栏，通透不挡视线；支持留门洞并登记碰撞防止穿模
    private static void CourtFenceLine(string name, bool alongX, float fixedCoord,
        float from, float to, float gapMin, float gapMax)
    {
        const float h = 4.2f, postStep = 3.0f, barT = 0.11f, postT = 0.20f, picketT = 0.07f;
        var fm = M("CourtFenceGreen");
        var spans = new List<Vector2>();
        if (gapMax <= from || gapMin >= to || gapMax <= gapMin)
            spans.Add(new Vector2(from, to));
        else
        {
            if (gapMin > from) spans.Add(new Vector2(from, gapMin));
            if (gapMax < to) spans.Add(new Vector2(gapMax, to));
        }
        for (int si = 0; si < spans.Count; si++)
        {
            float a = spans[si].x, b = spans[si].y;
            float len = b - a;
            if (len < 0.5f) continue;
            float mid = (a + b) * 0.5f;
            float rx = alongX ? mid : fixedCoord;
            float rz = alongX ? fixedCoord : mid;
            Box(name + "_上杆" + si, rx, rz, alongX ? len : barT, alongX ? barT : len, barT, fm, h - barT);
            Box(name + "_中杆" + si, rx, rz, alongX ? len : barT, alongX ? barT : len, barT, fm, h * 0.52f);
            Box(name + "_下杆" + si, rx, rz, alongX ? len : barT, alongX ? barT : len, barT, fm, 0.25f);
            int n = Mathf.Max(1, Mathf.RoundToInt(len / postStep));
            for (int k = 0; k <= n; k++)
            {
                float t = a + len * k / n;
                float px = alongX ? t : fixedCoord, pz = alongX ? fixedCoord : t;
                bool isPost = (k == 0 || k == n);
                float thick = isPost ? postT : picketT;
                Box(name + "_柱" + si + "_" + k, px, pz, thick, thick, h, fm);
            }
            // 碰撞盒（世界坐标，薄墙；门洞处不登记，可自由进出球场）
            BuildingColliders.Add(new Vector4(-rx, rz,
                (alongX ? len : barT + 0.10f) * 0.5f, (alongX ? barT + 0.10f : len) * 0.5f));
        }
    }

    private static void CourtEnclosure(string name, float cx, float cz, float w, float d, float gateW = 4.0f)
    {
        float x0 = cx - w * 0.5f, x1 = cx + w * 0.5f;
        float z0 = cz - d * 0.5f, z1 = cz + d * 0.5f;
        float gl = cx - gateW * 0.5f, gr = cx + gateW * 0.5f;
        CourtFenceLine(name + "_北", true, z0, x0, x1, gl, gr);  // 北侧留 4m 入口
        CourtFenceLine(name + "_南", true, z1, x0, x1, gl, gr);  // 南侧（朝新宿舍）留 4m 入口
        CourtFenceLine(name + "_西", false, x0, z0, z1, -1e9f, -1e9f);
        CourtFenceLine(name + "_东", false, x1, z0, z1, -1e9f, -1e9f);
    }

    private static void Lamp(string name, float x, float z)
    {
        // 避开建筑占地（含图书馆一楼展厅），防止路灯杆穿入室内
        foreach (var r in BuildingRects)
            if (x >= r.x - 1f && x <= r.x + r.width + 1f && z >= r.y - 1f && z <= r.y + r.height + 1f) return;
        // 避开运动场地（网球场等），防止灯杆立在球场/围栏内
        foreach (var r in FieldRects)
            if (x >= r.xMin - 0.5f && x <= r.xMax + 0.5f && z >= r.yMin - 0.5f && z <= r.yMax + 0.5f) return;
        var pole = Obj(name + "_杆", new Vector3(x, 2.6f, z), M("Lamp"), PrimitiveType.Cylinder);
        pole.transform.localScale = new Vector3(0.16f, 2.6f, 0.16f);
        var head = Obj(name + "_灯", new Vector3(x, 5.2f, z), M("WallCream"), PrimitiveType.Sphere);
        head.transform.localScale = new Vector3(0.8f, 0.5f, 0.8f);
    }

    // 体育场高杆照明灯（参考图操场四角的高杆灯）
    private static void FloodLight(string name, float x, float z)
    {
        float poleH = 12f;
        var pole = Obj(name + "_杆", new Vector3(x, poleH * 0.5f, z), M("Lamp"), PrimitiveType.Cylinder);
        pole.transform.localScale = new Vector3(0.30f, poleH * 0.5f, 0.30f);
        Box(name + "_灯架", x, z, 3.6f, 0.7f, 0.45f, M("Lamp"), poleH - 0.2f);
        for (int i = -1; i <= 1; i++)
        {
            var head = Obj(name + "_灯头", new Vector3(x + i * 1.25f, poleH - 0.2f, z), M("WallCream"), PrimitiveType.Cube);
            head.transform.localScale = new Vector3(0.85f, 0.55f, 0.55f);
        }
    }

    // 重建标准田径场：东西两端半圆弯道 + 南北两条直道，红色 5 条跑道，内缘正好贴着长方形草地足球场
    private static void BuildMainField(float cx, float cz)
    {
        CheckRiver("主操场", cx, cz, 22f);
        float halfS = 8.5f;   // 两端半圆圆心半距（= 长方形草地半宽，弯道圆心与草地东西端对齐）
        float rzIn  = 5.5f;   // 跑道内缘半圆半径（= 南北直道半宽 = 长方形草地半深）
        float lane  = 1.0f;   // 每条跑道宽，5 条共 5m
        float rzOut = rzIn + 5f * lane; // 跑道外缘半圆半径 = 10.5
        var lw = M("LineWhite");

        // 内圈红色场地：填满整个胶囊内缘（含两端半圆），与跑道严丝合缝，不露米白地面；
        // 仅中央长方形足球场保留绿色，足球场以外的区域全部为红色
        CreateCapsuleDisk("操场_绿色内场", cx, cz, halfS, rzIn, 0.06f, M("Track"));

        // 长方形草地足球场（17×11，南北边正好贴两条直道内缘 z=cz±rzIn，东西端正好是弯道圆心位置）
        float grassW = halfS * 2f, grassD = rzIn * 2f;
        Box("操场_长方形草地", cx, cz, grassW, grassD, 0.04f, M("FieldGreen"), 0.08f);

        // 足球场白线（居中，长方形草地内留 1m 边距）
        float fx = cx, fz = cz;
        float fw = 15f, fd = 9.5f;
        Box("操场_边线N", fx, fz - fd * 0.5f + 0.12f, fw, 0.22f, 0.03f, lw, 0.15f);
        Box("操场_边线S", fx, fz + fd * 0.5f - 0.12f, fw, 0.22f, 0.03f, lw, 0.15f);
        Box("操场_边线W", fx - fw * 0.5f + 0.12f, fz, 0.22f, fd, 0.03f, lw, 0.15f);
        Box("操场_边线E", fx + fw * 0.5f - 0.12f, fz, 0.22f, fd, 0.03f, lw, 0.15f);
        Box("操场_中线", fx, fz, 0.2f, fd, 0.03f, lw, 0.15f);
        CreateRing("操场_中圈", fx, fz, 1.6f, 1.6f, 0.92f, 0.16f, lw, 36);
        for (int s = -1; s <= 1; s += 2)
        {
            float gx = fx + s * (fw * 0.5f - 2.4f);
            Box("操场_禁区竖" + s, gx, fz, 0.2f, 6.0f, 0.03f, lw, 0.15f);
            Box("操场_禁区横" + s, fx + s * (fw * 0.5f - 1.2f), fz, 2.4f, 0.2f, 0.03f, lw, 0.15f);
            Box("操场_球门" + s, fx + s * (fw * 0.5f - 0.25f), fz, 0.3f, 3.2f, 0.9f, lw, 0.15f);
        }

        // 醒目红色胶囊形跑道（东西弯道+南北直道）+ 4 条分道线分成 5 条跑道 + 内外沿
        CreateCapsuleRing("操场_跑道", cx, cz, halfS, rzOut, rzIn, 0.11f, M("Track"));
        for (int k = 1; k <= 4; k++)
        {
            float rk = rzIn + lane * k;
            CreateCapsuleRing("操场_分道线" + k, cx, cz, halfS, rk + 0.06f, rk - 0.06f, 0.125f, lw);
        }
        CreateCapsuleRing("操场_内沿", cx, cz, halfS, rzIn + 0.06f, rzIn - 0.06f, 0.125f, lw);
        CreateCapsuleRing("操场_外沿", cx, cz, halfS, rzOut + 0.06f, rzOut - 0.06f, 0.125f, lw);

        // 语音播报触发点：足球场正中一个小的白色圆点，人站上去自动播报操场介绍
        // 逻辑 (cx,cz) = (14,-14) → 世界 (-14,-14)，与 CampusWalkthrough.fieldGuideCenter 一致
        var dot = Obj("操场_语音导览圆点", new Vector3(cx, 0.17f, cz), M("AudioDot"), PrimitiveType.Cylinder);
        dot.transform.localScale = new Vector3(1.4f, 0.06f, 1.4f); // 直径 1.4m、厚 6cm 的白色小圆点
        CreateRing("操场_语音导览圆点外圈", cx, cz, 0.95f, 0.95f, 0.86f, 0.16f, M("AudioDot"), 36);

        // 登记整个操场为石板路绕开区（人行道不穿过、不分隔球场）
        float extX = halfS + rzOut;
        FieldRects.Add(new Rect(cx - extX - 1f, cz - rzOut - 1f, (extX + 1f) * 2f, (rzOut + 1f) * 2f));

        ExcludeCircle(cx, cz, extX + 4.5f);
        Debug.Log("[CampusSceneBuilder] 标准田径场重建完成(东西弯道+南北直道, 红色场地+中央长方形草地足球场+语音导览白色圆点, v14)");
    }

    private static void Garden(string name, float cx, float cz, float rx, float rz)
    {
        var g = Obj(name + "_草坪", new Vector3(cx, 0.05f, cz), M("LawnDeep"), PrimitiveType.Cylinder);
        g.transform.localScale = new Vector3(rx * 2f, 0.06f, rz * 2f);
        var pedestal = Obj(name + "_基座", new Vector3(cx, 0.5f, cz), M("Plaza"), PrimitiveType.Cylinder);
        pedestal.transform.localScale = new Vector3(3.2f, 0.6f, 3.2f);
        var statue = Obj(name + "_雕塑", new Vector3(cx, 3.4f, cz), M("Statue"), PrimitiveType.Cylinder);
        statue.transform.localScale = new Vector3(1.4f, 3.0f, 1.4f);
        ExcludeCircle(cx, cz, rx * 0.5f);
    }

    /// <summary>按真实照片重建图书馆（整体旋转90°，主入口/大台阶朝向西门与东门）：深砖红方体 + 密集白色竖条窗 + 金色中庭槽 + 一楼实体校史馆展厅（可从东北方小门进入）+ 屋顶锥形采光天窗 + 东西两侧各一组大台阶</summary>
    private static void LibraryBuilding(float cx, float cz)
    {
        float w = 22f, d = 26f, h = 45.06f; // 旋转90°：长边 d 沿南北，东西立面宽 26 面向东门/西门；增为 8 层(门牌 2F~9F)后每层仍约 5.06m，楼梯间净空足够第一人称视点 2.2m 不碰头
        float plinth = 4.6f; // 一楼展厅层高（实体楼层，非架空底座，净高足够第一人称行走）
        float hallTop = 0.9f; // 一楼室内地面高度（与校史馆3阶小台阶齐平）
        float wallT = 0.55f; // 一楼外墙厚度
        CheckRiver("图书馆", cx, cz, 15f);
        var brick = M("LibBrick");
        var strip = M("LibStrip");
        var atrium = M("LibAtrium");
        var glassDark = M("LibGlassDark");
        var gold = M("GateGold");
        var stepMat = M("LibStep");
        var hallFloor = M("HallFloor");
        var hallWall = M("HallWall");

        // ===== 一楼实体展厅（不再是架空底座）：地板 + 四面实体墙 + 顶板 =====
        // 抬高地板至 hallTop（与校史馆3阶台阶齐平），铺暖色石砖
        Box("图书馆_一楼地板", cx, cz, w - wallT, d - wallT, hallTop, hallFloor, 0f);
        // 校史馆门洞参数：北墙靠东段（逻辑 hx=cx+6.5, hz=cz-d/2）
        float hx = cx + 6.5f;
        float hz = cz - d * 0.5f;
        float hallW = 4.2f;      // 门洞宽
        float doorH = 2.7f;      // 门洞净高（从 hallTop 起）
        float doorL = hx - hallW * 0.5f, doorR = hx + hallW * 0.5f;
        float wallH = plinth - hallTop; // 一楼墙高
        // 北墙：门洞左右两段 + 门洞上方过梁
        Box("图书馆_一楼北墙西", (cx - w * 0.5f + doorL) * 0.5f, hz, doorL - (cx - w * 0.5f), wallT, wallH, brick, hallTop);
        Box("图书馆_一楼北墙东", (doorR + cx + w * 0.5f) * 0.5f, hz, (cx + w * 0.5f) - doorR, wallT, wallH, brick, hallTop);
        Box("图书馆_一楼门楣墙", hx, hz, hallW, wallT, wallH - doorH, brick, hallTop + doorH);
        // 南墙 / 东墙 / 西墙（实体墙）
        Box("图书馆_一楼南墙", cx, cz + d * 0.5f, w, wallT, wallH, brick, hallTop);
        Box("图书馆_一楼东墙", cx + w * 0.5f, cz, wallT, d, wallH, brick, hallTop);
        Box("图书馆_一楼西墙", cx - w * 0.5f, cz, wallT, d, wallH, brick, hallTop);
        // 室内浅米色内墙饰面（让展厅明亮）
        Box("图书馆_展厅内墙南", cx, cz + d * 0.5f - wallT * 0.5f - 0.04f, w - wallT * 2f, 0.08f, wallH - 0.3f, hallWall, hallTop);
        Box("图书馆_展厅内墙东", cx + w * 0.5f - wallT * 0.5f - 0.04f, cz, 0.08f, d - wallT * 2f, wallH - 0.3f, hallWall, hallTop);
        Box("图书馆_展厅内墙西", cx - w * 0.5f + wallT * 0.5f + 0.04f, cz, 0.08f, d - wallT * 2f, wallH - 0.3f, hallWall, hallTop);
        // 一楼顶板（二楼楼板）+ 室内浅色吊顶（让展厅明亮）
        // 顶板顶面 4.50 低于 1F 白地板底面 4.54，留 0.04m 间隙，彻底避免共面 Z-fighting 闪动
        Box("图书馆_一楼顶板", cx, cz, w, d, 0.60f, brick, plinth - 0.7f);
        Box("图书馆_展厅吊顶", cx, cz, w - wallT * 2f, d - wallT * 2f, 0.10f, hallWall, plinth - 0.82f);
        // 主体完整图书馆：四面外墙 + 7 层实心白色楼板（地板=下层天花板）+ 东西门洞
        // 西北角留出折返楼梯间竖井 X∈[stairX0,stairX1], Z∈[stairZ0,stairZ1]，可逐级步行上到各层
        int floors = 8; // 主楼 8 层（门牌 2F~9F，一楼校史馆为 1F），与馆藏分布图一致
        float bodyH = h - plinth;
        float floorH = bodyH / floors;
        float shellT = 0.7f;
        float gateW = 6.0f;       // 东西门洞宽（沿 Z）
        float gateH = 3.2f;       // 东西门洞净高
        float gateZ0 = cz - gateW * 0.5f, gateZ1 = cz + gateW * 0.5f;
        const float stairX0 = -4.3f, stairX1 = 1.1f, stairZ0 = 1.7f, stairZ1 = 9.0f; // 楼梯间（逻辑坐标，西北角；南界南扩0.9m以容纳翻倍后的北拐角折返平台）
        float inX0 = cx - w * 0.5f + shellT, inX1 = cx + w * 0.5f - shellT;           // 内空 X
        float inZ0 = cz - d * 0.5f + shellT, inZ1 = cz + d * 0.5f - shellT;           // 内空 Z
        var whiteFloor = M("LibWhiteFloor");
        var whiteCeil = M("LibWhiteCeil");
        // 南、北整面外墙
        Box("图书馆_主体北墙", cx, cz - d * 0.5f + shellT * 0.5f, w, shellT, bodyH, brick, plinth);
        Box("图书馆_主体南墙", cx, cz + d * 0.5f - shellT * 0.5f, w, shellT, bodyH, brick, plinth);
        // 东、西外墙：门洞两侧 + 门洞上方过梁
        for (int side = -1; side <= 1; side += 2)
        {
            float wx = cx + side * (w * 0.5f - shellT * 0.5f);
            string tag = side > 0 ? "东" : "西";
            float zN0 = cz - d * 0.5f, zN1 = gateZ0;
            float zS0 = gateZ1, zS1 = cz + d * 0.5f;
            Box("图书馆_主体" + tag + "墙北", wx, (zN0 + zN1) * 0.5f, shellT, zN1 - zN0, bodyH, brick, plinth);
            Box("图书馆_主体" + tag + "墙南", wx, (zS0 + zS1) * 0.5f, shellT, zS1 - zS0, bodyH, brick, plinth);
            Box("图书馆_主体" + tag + "墙门楣", wx, cz, shellT, gateW, bodyH - gateH, brick, plinth + gateH);
        }
        // 1F 白色地板（顶=plinth，铺在一楼顶板之上；楼梯间底部站在此地板上）
        Box("图书馆_1F白地板", cx, cz, inX1 - inX0, inZ1 - inZ0, 0.06f, whiteFloor, plinth - 0.06f);
        // 2F~7F 实心楼板：上层米白格子地板（顶面=fy，供本层行走）+ 下层纯白天花板（底面=fy-slabT，供下层仰视）
        // 挖去西北角楼梯间洞（东块 + 南块）；两层贴合面方向相反且在实体内部，不会共面闪动
        float slabT = 0.28f, floorT = 0.06f;
        for (int f = 1; f < floors; f++)
        {
            float fy = plinth + f * floorH; // 该层地板顶面
            float yb = fy - slabT;          // 该层天花板底面（下层净空顶）
            float ex = (stairX1 + inX1) * 0.5f, ez = (inZ0 + inZ1) * 0.5f, ew = inX1 - stairX1, ed = inZ1 - inZ0;
            float sx = (inX0 + stairX1) * 0.5f, sz = (stairZ1 + inZ1) * 0.5f, sw = stairX1 - inX0, sd = inZ1 - stairZ1;
            Box("图书馆_地板东" + f, ex, ez, ew, ed, floorT, whiteFloor, fy - floorT);
            Box("图书馆_地板南" + f, sx, sz, sw, sd, floorT, whiteFloor, fy - floorT);
            Box("图书馆_天花东" + f, ex, ez, ew, ed, slabT - floorT, whiteCeil, yb);
            Box("图书馆_天花南" + f, sx, sz, sw, sd, slabT - floorT, whiteCeil, yb);
        }
        // 7F 白色天花板吊顶（屋顶下方，留出与 2F~7F 一致的净高）
        Box("图书馆_顶层白吊顶", cx, cz, inX1 - inX0, inZ1 - inZ0, 0.10f, whiteCeil, h - 0.30f);
        // 檐口（镂空一圈，不压住 7F 室内净高）+ 屋顶
        float eaveT = 1.1f;
        Box("图书馆_檐口北", cx, cz - (d + 1f) * 0.5f + eaveT * 0.5f, w + 1f, eaveT, 0.8f, M("RoofRed"), h - 0.8f);
        Box("图书馆_檐口南", cx, cz + (d + 1f) * 0.5f - eaveT * 0.5f, w + 1f, eaveT, 0.8f, M("RoofRed"), h - 0.8f);
        Box("图书馆_檐口东", cx + (w + 1f) * 0.5f - eaveT * 0.5f, cz, eaveT, d + 1f - eaveT * 2f, 0.8f, M("RoofRed"), h - 0.8f);
        Box("图书馆_檐口西", cx - (w + 1f) * 0.5f + eaveT * 0.5f, cz, eaveT, d + 1f - eaveT * 2f, 0.8f, M("RoofRed"), h - 0.8f);
        Box("图书馆_屋顶", cx, cz, w + 0.4f, d + 0.4f, 0.6f, M("RoofRed"), h);

        // 密集白色竖条窄窗（四面，8 层，中部让出金色中庭槽）
        int nx = 12, nz = 14;
        for (int f = 0; f < floors; f++)
        {
            float y = plinth + f * floorH + 0.3f;
            for (int c = 0; c < nx; c++)
            {
                float x = cx - w * 0.5f + (c + 0.5f) * (w / nx);
                if (Mathf.Abs(x - cx) < 3.6f) continue;
                Box("图书馆_竖窗", x, cz - d * 0.5f - 0.06f, 0.5f, 0.12f, floorH * 0.72f, strip, y);
                Box("图书馆_竖窗", x, cz + d * 0.5f + 0.06f, 0.5f, 0.12f, floorH * 0.72f, strip, y);
            }
            for (int c = 0; c < nz; c++)
            {
                float z = cz - d * 0.5f + (c + 0.5f) * (d / nz);
                if (Mathf.Abs(z - cz) < 3.6f) continue;
                Box("图书馆_竖窗", cx - w * 0.5f - 0.06f, z, 0.12f, 0.5f, floorH * 0.72f, strip, y);
                Box("图书馆_竖窗", cx + w * 0.5f + 0.06f, z, 0.12f, 0.5f, floorH * 0.72f, strip, y);
            }
        }

        // 四面中部凹入金色/木色中庭槽 + 横向深色玻璃凹廊带（东西门洞处留空，保证可通行）
        Box("图书馆_中庭南", cx, cz + d * 0.5f + 0.03f, 7f, 0.14f, bodyH - 1.2f, atrium, plinth + 0.6f);
        Box("图书馆_中庭北", cx, cz - d * 0.5f - 0.03f, 7f, 0.14f, bodyH - 1.2f, atrium, plinth + 0.6f);
        // 中庭槽底抬高到门楣顶之上（plinth+gateH+0.42），与东西门楣零重叠，杜绝共面穿模
        float ewAtriumBase = plinth + gateH + 0.42f;
        float ewAtriumH = h - 0.8f - ewAtriumBase;
        Box("图书馆_中庭东", cx + w * 0.5f + 0.03f, cz, 0.14f, 7f, ewAtriumH, atrium, ewAtriumBase);
        Box("图书馆_中庭西", cx - w * 0.5f - 0.03f, cz, 0.14f, 7f, ewAtriumH, atrium, ewAtriumBase);
        for (int f = 1; f < floors; f++)
        {
            float y = plinth + f * floorH;
            Box("图书馆_中庭层南", cx, cz + d * 0.5f + 0.10f, 7f, 0.10f, 0.55f, glassDark, y);
            Box("图书馆_中庭层北", cx, cz - d * 0.5f - 0.10f, 7f, 0.10f, 0.55f, glassDark, y);
            if (y - 0.275f > plinth + gateH) // 门洞净高以上才放东西层带，避免挡门
            {
                Box("图书馆_中庭层东", cx + w * 0.5f + 0.10f, cz, 0.10f, 7f, 0.55f, glassDark, y);
                Box("图书馆_中庭层西", cx - w * 0.5f - 0.10f, cz, 0.10f, 7f, 0.55f, glassDark, y);
            }
        }
        // 东、西主入口：金色牌匾 + 自动双开门（原蓝色玻璃门厅改为可推开的门，朝向东门、西门）
        Box("图书馆_牌匾东", cx + w * 0.5f + 0.18f, cz, 0.22f, 5.6f, 1.5f, gold, h - 4.5f);
        Box("图书馆_牌匾西", cx - w * 0.5f - 0.18f, cz, 0.22f, 5.6f, 1.5f, gold, h - 4.5f);
        const float libTrimW = 0.42f, libTrimT = 0.22f;
        float ewFace = w * 0.5f + libTrimT * 0.5f - 0.02f;
        // 门扇顶几乎贴合门楣底（留 0.015m 防摩擦）、两扇中缝收窄至 0.05m，消除门顶与门中的穿帮缝
        float libLeafW = gateW * 0.5f - 0.025f, libLeafH = gateH - 0.015f, libLeafT = 0.10f;
        for (int side = -1; side <= 1; side += 2)
        {
            float wx = cx + side * ewFace;
            float worldDoorX = -wx;
            string tag = side > 0 ? "东" : "西";
            // 门套贴合外墙面（左右立柱 + 门楣）
            Box("图书馆_" + tag + "门框北", wx, gateZ0 - libTrimW * 0.5f, libTrimT, libTrimW, gateH, gold, plinth);
            Box("图书馆_" + tag + "门框南", wx, gateZ1 + libTrimW * 0.5f, libTrimT, libTrimW, gateH, gold, plinth);
            Box("图书馆_" + tag + "门楣", wx, cz, libTrimT, gateW + libTrimW * 2f, 0.42f, gold, plinth + gateH);
            // 门槛铺装，衔接大台阶顶端
            Box("图书馆_" + tag + "门槛", cx + side * (w * 0.5f + 0.3f), cz, 0.9f, gateW, 0.16f, stepMat, plinth - 0.16f);
            // 自动双开门：铰链沿 Z 布置（baseYaw=90，使门扇沿 ±Z 展开、绕 Y 向室内推开）
            bool east = side > 0;
            float signN = east ? 1f : -1f;   // 北扇开门旋转符号（东门朝世界+X=室内，西门朝世界-X=室内）
            float signS = -signN;
            var pN = MakeDoorLeaf("图书馆_" + tag + "门扇北", worldDoorX, gateZ0, plinth,
                -libLeafW * 0.5f, libLeafW, libLeafH, libLeafT, gold, glassDark, 90f);
            var pS = MakeDoorLeaf("图书馆_" + tag + "门扇南", worldDoorX, gateZ1, plinth,
                libLeafW * 0.5f, libLeafW, libLeafH, libLeafT, gold, glassDark, 90f);
            LibAutoDoors.Add(new AutoDoorSpec
            {
                Name = "图书馆_" + tag + "自动门",
                LeftPivot = pN, RightPivot = pS,
                Center = new Vector2(worldDoorX, cz),
                Barrier = new Vector4(worldDoorX, cz, libTrimT * 0.5f + 0.15f, gateW * 0.5f),
                BaseYaw = 90f, LeftSign = signN, RightSign = signS
            });
            // 门框立柱碰撞（门洞 [gateZ0,gateZ1] 保持畅通，由自动门阻挡盒控制通行）
            AddCollider(new Vector4(worldDoorX, gateZ0 - libTrimW * 0.5f, libTrimT * 0.5f + 0.15f, libTrimW * 0.5f + 0.15f), plinth - 0.5f);
            AddCollider(new Vector4(worldDoorX, gateZ1 + libTrimW * 0.5f, libTrimT * 0.5f + 0.15f, libTrimW * 0.5f + 0.15f), plinth - 0.5f);
        }

        // 西北角折返楼梯（可逐级步行上到 1F~8F）+ 每层楼梯间门牌 + 各层阅览桌椅
        BuildLibraryStairs(cx, cz, plinth, floorH, floors, stairX0, stairX1, stairZ0, stairZ1, inX0, inX1, inZ0, inZ1, gateZ0, gateZ1);
        BuildLibraryDesks(plinth, floorH, floors, stairX0, stairX1, stairZ0, stairZ1, inX0, inX1, inZ0, inZ1);
        LibraryHallZone = new Vector4(-cx, cz, w * 0.5f - 0.4f, d * 0.5f - 0.4f);
        LibraryFloorBaseY = plinth;
        LibraryFloorStep = floorH;

        // 各层进门处语音导览白色圆点：楼梯间南门出来后走廊正中（逻辑 X=-1.6, Z=10.3 → 世界 X=1.6, Z=10.3）
        // 紧贴本层楼面 yF=plinth+f*floorH，偏离阅览桌椅与东西门进出通道；站上去播报本层主要功能
        const float dotLogicalX = -1.6f, dotLogicalZ = 10.3f;
        for (int f = 0; f < floors; f++)
        {
            float yF = plinth + f * floorH;
            var floorDot = Obj("图书馆_" + (f + 2) + "F_语音导览圆点",
                new Vector3(dotLogicalX, yF + 0.05f, dotLogicalZ), M("AudioDot"), PrimitiveType.Cylinder);
            floorDot.transform.localScale = new Vector3(1.4f, 0.06f, 1.4f);
            CreateRing("图书馆_" + (f + 2) + "F_语音导览圆点外圈",
                dotLogicalX, dotLogicalZ, 0.95f, 0.95f, 0.86f, yF + 0.045f, M("AudioDot"), 36);
            LibraryFloorGuideCenters.Add(new Vector3(-dotLogicalX, yF, dotLogicalZ));
        }

        // 屋顶 4 个锥形玻璃采光天窗
        float[,] tops = { { -5f, -7f }, { 5f, -7f }, { -5f, 7f }, { 5f, 7f } };
        for (int i = 0; i < 4; i++)
            Pyramid("图书馆_采光天窗" + i, cx + tops[i, 0], cz + tops[i, 1], 4.2f, 4.2f, 4.5f, atrium, h + 0.6f);

        // 东、西两侧各一组对称大台阶（朝向东门与西门）：沿 Z 分南北两组台阶 + 中间缓坡 + 外侧石质斜栏
        float stairDepth = 7f, gap = 3f, groupW = 9.5f;
        int steps = 8;
        float stepD = stairDepth / steps, stepH = plinth / steps;
        float groupOff = (gap + groupW) * 0.5f;
        float railZoff = groupOff + groupW * 0.5f + 0.45f;
        for (int side = -1; side <= 1; side += 2) // -1 西向(西门)，+1 东向(东门)
        {
            float x0 = cx + side * (w * 0.5f);
            string tag = side > 0 ? "东" : "西";
            for (int s = 0; s < steps; s++)
            {
                float x = x0 + side * (s + 0.5f) * stepD;
                float sh = stepH * (steps - s); // 由外向内逐级升高
                Box("图书馆_" + tag + "南台阶", x, cz + groupOff, stepD + 0.02f, groupW, sh, stepMat, 0f);
                Box("图书馆_" + tag + "北台阶", x, cz - groupOff, stepD + 0.02f, groupW, sh, stepMat, 0f);
                // 外侧石质斜栏
                Box("图书馆_" + tag + "斜栏南", x, cz + railZoff, stepD + 0.02f, 0.7f, sh + 1.0f, brick, 0f);
                Box("图书馆_" + tag + "斜栏北", x, cz - railZoff, stepD + 0.02f, 0.7f, sh + 1.0f, brick, 0f);
            }
            for (int s = 0; s < steps * 2; s++) // 中间缓坡通道
            {
                float x = x0 + side * (s + 0.5f) * (stepD * 0.5f);
                float sh = stepH * (steps - s * 0.5f);
                Box("图书馆_" + tag + "中坡道", x, cz, stepD * 0.5f + 0.02f, gap, sh, M("Plaza"), 0f);
            }
            // 台阶斜栏碰撞盒（世界坐标，防止从侧面穿入台阶；台阶正面可自由上下）
            float wx0 = -x0;                 // 内缘世界 X
            float railCx = -(x0 + side * stairDepth * 0.5f);
            float railHalfX = stairDepth * 0.5f + 0.2f;
            BuildingColliders.Add(new Vector4(railCx, cz + railZoff, railHalfX, 0.45f));
            BuildingColliders.Add(new Vector4(railCx, cz - railZoff, railHalfX, 0.45f));
            // 台阶区（世界坐标：内缘X, 中心Z, 纵深, 带符号顶高；符号=世界向外延伸方向 = -side）
            StairZones.Add(new Vector4(wx0, cz, stairDepth, -side * plinth));
        }

        Exclude(cx, cz, w + stairDepth * 2f + 4f, d + 4f);
        BuildingRects.Add(new Rect(cx - w * 0.5f - stairDepth, cz - d * 0.5f, w + stairDepth * 2f, d));
        // 一楼四面墙分段碰撞盒（世界坐标 = 逻辑X取反，仅 1F 高度 <plinth-1.4 生效），北墙在校史馆门洞 [doorL,doorR] 处留缺口，使人可进门参观
        float halfT = wallT * 0.5f;
        float f1MaxY = plinth - 1.4f;
        AddCollider(new Vector4(-((cx - w * 0.5f + doorL) * 0.5f), hz, (doorL - (cx - w * 0.5f)) * 0.5f, halfT), -100f, f1MaxY); // 北墙西段
        AddCollider(new Vector4(-((doorR + cx + w * 0.5f) * 0.5f), hz, ((cx + w * 0.5f) - doorR) * 0.5f, halfT), -100f, f1MaxY); // 北墙东段
        AddCollider(new Vector4(-cx, cz + d * 0.5f, w * 0.5f, halfT), -100f, f1MaxY);  // 南墙
        AddCollider(new Vector4(-(cx + w * 0.5f), cz, halfT, d * 0.5f), -100f, f1MaxY); // 东墙(1F)
        AddCollider(new Vector4(-(cx - w * 0.5f), cz, halfT, d * 0.5f), -100f, f1MaxY); // 西墙(1F)

        // 2F 以上主体外墙碰撞盒（仅脚底 >= plinth-1.4 生效），东西墙在门洞 [gateZ0,gateZ1] 留缺口
        float f2MinY = plinth - 1.4f;
        float shellHalf = shellT * 0.5f + 0.15f;
        AddCollider(new Vector4(-cx, cz - d * 0.5f + shellT * 0.5f, w * 0.5f, shellHalf), f2MinY);  // 北墙
        AddCollider(new Vector4(-cx, cz + d * 0.5f - shellT * 0.5f, w * 0.5f, shellHalf), f2MinY);  // 南墙
        for (int side = -1; side <= 1; side += 2)
        {
            float worldX = -(cx + side * (w * 0.5f - shellT * 0.5f));
            float zN0 = cz - d * 0.5f, zN1 = gateZ0;
            float zS0 = gateZ1, zS1 = cz + d * 0.5f;
            AddCollider(new Vector4(worldX, (zN0 + zN1) * 0.5f, shellHalf, (zN1 - zN0) * 0.5f), f2MinY);
            AddCollider(new Vector4(worldX, (zS0 + zS1) * 0.5f, shellHalf, (zS1 - zS0) * 0.5f), f2MinY);
        }
        Bush(cx - 21f, cz - 16f, 1.3f);
        Bush(cx + 21f, cz - 16f, 1.3f);
        Bush(cx - 21f, cz + 16f, 1.3f);
        Bush(cx + 21f, cz + 16f, 1.3f);

        // ================= 校史馆自动双开门（图书馆东北方、一楼展厅，3阶小台阶朝北）=================
        // 门套贴合北墙外表面、与门楣墙错开，杜绝部件穿插与共面穿模；玻璃双开门靠玩家靠近自动推开
        float outerZ = hz - wallT * 0.5f;   // 北墙外表面
        float trimZ = outerZ - 0.09f;       // 门套中心（厚 0.18，紧贴外表面，不嵌入墙体）
        const float trimT = 0.18f, trimW = 0.56f;
        Box("校史馆_门框左", doorL - trimW * 0.5f, trimZ, trimW, trimT, doorH, atrium, hallTop);
        Box("校史馆_门框右", doorR + trimW * 0.5f, trimZ, trimW, trimT, doorH, atrium, hallTop);
        Box("校史馆_门楣", hx, trimZ, hallW + trimW * 2f, trimT, 0.45f, atrium, hallTop + doorH);
        // 门框立柱碰撞盒（世界坐标；门洞 [doorL,doorR] 保持畅通，不挡入口）
        BuildingColliders.Add(new Vector4(-(doorL - trimW * 0.5f), hz, trimW * 0.5f, wallT * 0.5f + 0.15f));
        BuildingColliders.Add(new Vector4(-(doorR + trimW * 0.5f), hz, trimW * 0.5f, wallT * 0.5f + 0.15f));
        // 金色牌匾「校史馆」（SDF 文字，朝北 -Z，不镜像），与门楣齐平、位于其正上方
        Box("校史馆_牌匾底", hx, trimZ, 3.4f, 0.16f, 0.95f, gold, hallTop + doorH + 0.50f);
        HallText("校史馆_牌匾文字", "校史馆", new Vector3(-hx, hallTop + doorH + 0.95f, trimZ - 0.10f),
            Vector3.zero, new Color(0.96f, 0.80f, 0.36f, 1f), 2.9f, 0.72f, 32f);

        // 自动双开门：两扇玻璃门 + 金色门框，各挂在门洞一侧铰链下，玩家靠近自动向室内(+Z)推开
        // 用世界坐标构建（Obj 对 X 取反，故门洞世界 X 中心 = -hx，两铰链在 -doorL 与 -doorR）
        float leafW = hallW * 0.5f - 0.025f;
        float leafH = doorH - 0.015f; // 门扇顶贴门楣底、两扇中缝收窄，消除透缝
        float leafT = 0.10f;
        // 铰链 A：世界 X = -doorL（较大者，门扇朝 -X 延伸），铰链 B：世界 X = -doorR（较小者，门扇朝 +X 延伸）
        float worldHingeNegX = -doorL;
        float worldHingePosX = -doorR;
        AutoDoorPivotNegX = MakeDoorLeaf("校史馆_左门扇", worldHingeNegX, hz, hallTop, -leafW * 0.5f, leafW, leafH, leafT, atrium, glassDark);
        AutoDoorPivotPosX = MakeDoorLeaf("校史馆_右门扇", worldHingePosX, hz, hallTop, leafW * 0.5f, leafW, leafH, leafT, atrium, glassDark);
        AutoDoorCenter = new Vector2(-hx, hz);
        AutoDoorBarrier = new Vector4(-hx, hz, hallW * 0.5f, wallT * 0.5f + 0.15f);

        // 3 阶小台阶（由外向内逐级升高，靠墙最高 hallTop=0.9）
        int hSteps = 3;
        float hStepD = 0.5f, hStepW = hallW + 1.2f;
        float hStepH = hallTop / hSteps;
        for (int s = 0; s < hSteps; s++)
        {
            float z = hz - (s + 0.5f) * hStepD; // s=0 靠墙(Z=hz-0.25)，s=2 最北(Z=hz-1.25)
            float sh = hStepH * (hSteps - s);   // 靠墙最高、向外逐级降低：0.9, 0.6, 0.3
            Box("校史馆_台阶" + s, hx, z, hStepW, hStepD + 0.02f, sh, stepMat, 0f);
            // 两侧小石栏（随台阶升高，防侧穿）
            Box("校史馆_台阶栏左" + s, hx - hStepW * 0.5f - 0.25f, z, 0.5f, hStepD + 0.02f, sh + 0.8f, brick, 0f);
            Box("校史馆_台阶栏右" + s, hx + hStepW * 0.5f + 0.25f, z, 0.5f, hStepD + 0.02f, sh + 0.8f, brick, 0f);
        }
        // 两侧小石栏碰撞盒（世界坐标，防从侧面穿入台阶；正面可自由上下）
        float hRailZ = hz - hSteps * hStepD * 0.5f;
        float hRailHalfZ = hSteps * hStepD * 0.5f + 0.15f;
        BuildingColliders.Add(new Vector4(-(hx - hStepW * 0.5f - 0.25f), hRailZ, 0.35f, hRailHalfZ));
        BuildingColliders.Add(new Vector4(-(hx + hStepW * 0.5f - 0.25f), hRailZ, 0.35f, hRailHalfZ));
        // 校史馆小台阶区（世界坐标：中心X, 内缘Z(靠墙), 纵深, 顶高）
        AnnexStairZone = new Vector4(-hx, hz, hSteps * hStepD, hallTop);
        // 一楼展厅地面高度区（世界坐标：中心X, 中心Z, 半宽, 半深；地面高 hallTop，Z 覆盖门洞门槛与台阶内缘无缝衔接）
        HallFloorZone = new Vector4(-cx, cz, w * 0.5f - wallT, d * 0.5f);
        HallFloorHeight = hallTop;
        Exclude(hx, hz - hSteps * hStepD * 0.5f, hallW + 3f, hSteps * hStepD + 2f);
        BuildingRects.Add(new Rect(hx - hStepW * 0.5f - 0.5f, hz - hSteps * hStepD, hStepW + 1f, hSteps * hStepD));

        // ================= 一楼展厅：浙大宁波理工学院建校历史陈列 =================
        BuildHistoryExhibit(cx, cz, w, d, wallT, hallTop, plinth, hx, hz);
        Debug.Log("[CampusSceneBuilder] 图书馆按照片重建完成：一楼实体校史馆展厅(可进门参观) + 东西两侧大台阶");
    }

    /// <summary>
    /// 图书馆西北角折返楼梯（U 型双跑，可逐级步行上到 2F~9F；校史馆为1F）：
    /// 每层南墙设带楼层号（2F~9F）的门，进门→西跑向北上半层→北折返平台→东跑向南上半层→到达上一层南平台。
    /// 楼层间以白色实心楼板/天花板隔开，登记楼梯间高度跟随参数与碰撞。
    /// </summary>
    private static void BuildLibraryStairs(float cx, float cz, float plinth, float floorH,
        int floors, float sx0, float sx1, float sz0, float sz1,
        float inX0, float inX1, float inZ0, float inZ1, float gateZ0, float gateZ1)
    {
        var gold = M("GateGold");
        var stepMat = M("LibStep");
        var whiteFloor = M("LibWhiteFloor");
        var innerWall = M("LibInnerWall");
        var doorWood = M("LibDoorWood");
        float bodyH = floorH * floors;

        // 北拐角折返平台纵深翻倍：0.9m(sz0..2.6) → 1.8m(sz0..3.5)，跑区整体南移0.9m保持原长，楼梯间南界同步到9.0
        const float zRunStart = 3.5f, zRunEnd = 7.6f;   // 跑区 Z 范围（北折返平台在 sz0..zRunStart，南平台在 zRunEnd..sz1-wallT）
        // 两跑加宽铺满竖井宽度：西跑 X∈[sx0,sx1-wallT 的左跑区] 贴合主体西墙、东跑贴合东井壁，消除踏步与墙之间的贯通竖缝
        const float xA = -3.0f, xB = -0.375f, flightWA = 2.6f, flightWB = 2.25f, dividerX = -1.6f;
        const float doorL = -2.9f, doorR = -0.3f, doorH = 3.35f, wallT = 0.35f;
        int nSteps = 14;
        float tread = (zRunEnd - zRunStart) / nSteps;
        float halfH = floorH * 0.5f;
        float rise = halfH / nSteps;

        // 所有楼梯间井壁严格落在竖井内侧（X≤sx1、Z≤sz1），与楼板东块/南块仅边界相接、零重叠穿模
        // 东井壁：X∈[sx1-wallT,sx1]，Z∈[sz0,sz1-wallT]（止于南井壁内表面，避开拐角重叠）
        float eastWallX = sx1 - wallT * 0.5f;
        float eastWallZ0 = sz0, eastWallZ1 = sz1 - wallT;
        Box("图书馆_楼梯间东井壁", eastWallX, (eastWallZ0 + eastWallZ1) * 0.5f,
            wallT, eastWallZ1 - eastWallZ0, bodyH, innerWall, plinth);
        AddCollider(new Vector4(-eastWallX, (eastWallZ0 + eastWallZ1) * 0.5f,
            wallT * 0.5f + 0.10f, (eastWallZ1 - eastWallZ0) * 0.5f), plinth - 0.5f);
        // 南井壁：Z∈[sz1-wallT,sz1]，门洞两侧立柱（全高）+ 每层门楣过梁
        float southWallZ = sz1 - wallT * 0.5f;
        float pLW = doorL - sx0, pRW = sx1 - doorR;
        Box("图书馆_楼梯间南壁西柱", (sx0 + doorL) * 0.5f, southWallZ, pLW, wallT, bodyH, innerWall, plinth);
        Box("图书馆_楼梯间南壁东柱", (doorR + sx1) * 0.5f, southWallZ, pRW, wallT, bodyH, innerWall, plinth);
        AddCollider(new Vector4(-((sx0 + doorL) * 0.5f), southWallZ, pLW * 0.5f + 0.10f, wallT * 0.5f + 0.10f), plinth - 0.5f);
        AddCollider(new Vector4(-((doorR + sx1) * 0.5f), southWallZ, pRW * 0.5f + 0.10f, wallT * 0.5f + 0.10f), plinth - 0.5f);

        for (int f = 0; f < floors; f++)
        {
            float yF = plinth + f * floorH;
            // 南平台（进入门后的休息平台，落在井壁内侧，与走廊齐平）：1F 已由 1F 白地板覆盖，2F~7F 单独铺板
            if (f > 0)
            {
                Box("图书馆_南平台" + f, (sx0 + sx1 - wallT) * 0.5f, (zRunEnd + sz1 - wallT) * 0.5f,
                    sx1 - wallT - sx0, sz1 - wallT - zRunEnd, 0.24f, whiteFloor, yF - 0.24f);
                // 门洞门槛板：补齐 Z∈[sz1-wallT,sz1] 门洞深度，与走廊楼板南块边界相接、零重叠
                Box("图书馆_南平台门槛" + f, (doorL + doorR) * 0.5f, southWallZ,
                    doorR - doorL, wallT, 0.24f, whiteFloor, yF - 0.24f);
            }
            // 门楣过梁（门洞上方，落在南井壁内侧，止于上层南平台底面以免穿模）
            Box("图书馆_楼梯门楣" + f, (doorL + doorR) * 0.5f, southWallZ,
                doorR - doorL, wallT, floorH - doorH - 0.24f, innerWall, yF + doorH);
            // 门框（深木色，贴合南井壁外侧 Z=sz1，零嵌入）+ 楼层号门牌（朝南 +Z，面向走廊）
            float faceZ = sz1 + 0.07f;
            // 立柱止于顶横梁底面（doorH-0.18），避免立柱与横梁在拐角重叠穿模
            Box("图书馆_楼梯门框左" + f, doorL - 0.10f, faceZ, 0.20f, 0.14f, doorH - 0.18f, doorWood, yF);
            Box("图书馆_楼梯门框右" + f, doorR + 0.10f, faceZ, 0.20f, 0.14f, doorH - 0.18f, doorWood, yF);
            Box("图书馆_楼梯门框顶" + f, (doorL + doorR) * 0.5f, faceZ, doorR - doorL + 0.40f, 0.14f, 0.18f, doorWood, yF + doorH - 0.18f);
            Box("图书馆_楼梯门牌底" + f, (doorL + doorR) * 0.5f, faceZ + 0.04f, 1.45f, 0.08f, 0.42f, gold, yF + doorH + 0.02f);
            // 校史馆为1F，图书馆主楼从2F起算：楼梯间八层门牌标号 2F~9F
            HallText("图书馆_楼梯楼层号" + (f + 2), (f + 2) + "F",
                new Vector3(-(doorL + doorR) * 0.5f, yF + doorH + 0.24f, faceZ + 0.10f),
                new Vector3(0f, 180f, 0f), new Color(0.28f, 0.14f, 0.10f, 1f), 1.05f, 0.34f, 30f);

            if (f >= floors - 1) continue; // 顶层无上行楼梯
            // 北折返平台（高度 yF+halfH，X 止于东井壁内表面以免穿模）
            Box("图书馆_北折返平台" + f, (sx0 + sx1 - wallT) * 0.5f, (sz0 + zRunStart) * 0.5f,
                sx1 - wallT - sx0, zRunStart - sz0, 0.24f, whiteFloor, yF + halfH - 0.24f);
            // 西跑（向北上行，yF → yF+halfH）：X∈[sx0,-1.7] 贴合主体西墙与隔墙，两侧各加0.01m余量杜绝缝隙
            for (int s = 0; s < nSteps; s++)
            {
                float zc = zRunEnd - (s + 0.5f) * tread;
                float top = yF + (s + 1) * rise;
                Box("图书馆_楼梯A" + f + "_" + s, xA, zc, flightWA + 0.02f, tread + 0.02f, top - yF, stepMat, yF);
            }
            // 东跑（向南上行，yF+halfH → yF+floorH）：X∈[-1.5,sx1-wallT] 贴合隔墙与东井壁
            for (int s = 0; s < nSteps; s++)
            {
                float zc = zRunStart + (s + 0.5f) * tread;
                float top = yF + halfH + (s + 1) * rise;
                Box("图书馆_楼梯B" + f + "_" + s, xB, zc, flightWB + 0.02f, tread + 0.02f, top - (yF + halfH), stepMat, yF + halfH);
            }
            // 两跑之间分隔矮墙（仅跑区，防止中途横跨），碰撞按层高区间
            Box("图书馆_楼梯隔墙" + f, dividerX, (zRunStart + zRunEnd) * 0.5f, 0.20f, zRunEnd - zRunStart, floorH, innerWall, yF);
            AddCollider(new Vector4(-dividerX, (zRunStart + zRunEnd) * 0.5f, 0.10f + 0.05f, (zRunEnd - zRunStart) * 0.5f), yF - 0.1f, yF + floorH - 0.1f);
        }

        // 登记楼梯间高度跟随参数（世界坐标：minX,maxX,minZ,maxZ；逻辑 X 取反）
        StairwellZone = new Vector4(-sx1, -sx0, sz0, sz1);
        StairwellBaseY = plinth;
        StairwellFloorH = floorH;
        StairwellFloors = floors;
        StairwellRunZ0 = zRunStart;
        StairwellRunZ1 = zRunEnd;
        StairwellDivLogicalX = dividerX;
    }

    /// <summary>各楼层阅览桌与凳子（避开楼梯间、东西门进出通道与中央过道）</summary>
    private static void BuildLibraryDesks(float plinth, float floorH, int floors,
        float sx0, float sx1, float sz0, float sz1,
        float inX0, float inX1, float inZ0, float inZ1)
    {
        float[] xs = { 1.0f, 4.5f, 8.0f, 11.5f, 14.5f };
        float[] zs = { 4.0f, 7.0f, 11.0f, 14.5f, 18.0f, 21.5f, 24.5f };
        for (int f = 0; f < floors; f++)
        {
            float yF = plinth + f * floorH;
            for (int xi = 0; xi < xs.Length; xi++)
            {
                for (int zi = 0; zi < zs.Length; zi++)
                {
                    float x = xs[xi], z = zs[zi];
                    // 避开楼梯间竖井（含 0.6m 余量）与东西门进出通道
                    if (x >= sx0 - 0.6f && x <= sx1 + 0.6f && z >= sz0 - 0.6f && z <= sz1 + 0.6f) continue;
                    if (z >= 11.0f && z <= 17.0f && (x <= inX0 + 1.8f || x >= inX1 - 1.8f)) continue;
                    string tag = "图书馆_桌" + (f + 1) + "F_" + xi + "_" + zi;
                    // 桌面 + 两侧桌腿板
                    Box(tag + "_面", x, z, 1.6f, 0.8f, 0.08f, M("LibDeskWood"), yF + 0.72f);
                    Box(tag + "_腿L", x - 0.68f, z, 0.10f, 0.70f, 0.72f, M("LibStoolWood"), yF);
                    Box(tag + "_腿R", x + 0.68f, z, 0.10f, 0.70f, 0.72f, M("LibStoolWood"), yF);
                    // 南北各一张凳子（凳面 + 凳腿）
                    for (int sd = -1; sd <= 1; sd += 2)
                    {
                        float sz = z + sd * 0.72f;
                        Box(tag + "_凳面" + sd, x, sz, 0.42f, 0.42f, 0.06f, M("LibStoolWood"), yF + 0.42f);
                        Box(tag + "_凳腿" + sd, x, sz, 0.10f, 0.10f, 0.42f, M("LibDeskWood"), yF);
                    }
                    // 桌子碰撞盒（仅本层生效，防止穿桌）
                    AddCollider(new Vector4(-x, z, 0.85f, 0.45f), yF - 0.1f, yF + 0.95f);
                }
            }
        }
    }

    /// <summary>
    /// 创建一扇自动门：返回铰链 pivot（世界坐标定位，门扇为其子物体，沿 ±X 延伸半扇宽）。
    /// 运行时旋转该 pivot.localRotation.y 即可绕铰链推开，门框金边随门扇一同转动。
    /// </summary>
    private static Transform MakeDoorLeaf(string name, float hingeWorldX, float hingeZ, float baseY,
        float leafOffsetX, float leafW, float leafH, float leafT, Material frameMat, Material glassMat,
        float baseYaw = 0f)
    {
        var pivot = new GameObject(name + "_铰链");
        pivot.transform.SetParent(_root, false);
        pivot.transform.position = new Vector3(hingeWorldX, baseY, hingeZ);
        pivot.transform.localRotation = Quaternion.Euler(0f, baseYaw, 0f);

        // 玻璃门扇本体
        var leaf = GameObject.CreatePrimitive(PrimitiveType.Cube);
        leaf.name = name;
        leaf.transform.SetParent(pivot.transform, false);
        leaf.transform.localPosition = new Vector3(leafOffsetX, leafH * 0.5f, 0f);
        leaf.transform.localScale = new Vector3(leafW - 0.10f, leafH - 0.10f, leafT);
        leaf.GetComponent<Renderer>().sharedMaterial = glassMat;
        UnityEngine.Object.DestroyImmediate(leaf.GetComponent<Collider>());

        // 金色门框（左右竖挺 + 上下横挺，围住玻璃）
        float bar = 0.10f;
        var frameParts = new[]
        {
            new { p = new Vector3(leafOffsetX - leafW * 0.5f + bar * 0.5f, leafH * 0.5f, 0f), s = new Vector3(bar, leafH, leafT + 0.02f) },
            new { p = new Vector3(leafOffsetX + leafW * 0.5f - bar * 0.5f, leafH * 0.5f, 0f), s = new Vector3(bar, leafH, leafT + 0.02f) },
            new { p = new Vector3(leafOffsetX, bar * 0.5f, 0f), s = new Vector3(leafW, bar, leafT + 0.02f) },
            new { p = new Vector3(leafOffsetX, leafH - bar * 0.5f, 0f), s = new Vector3(leafW, bar, leafT + 0.02f) },
        };
        for (int i = 0; i < frameParts.Length; i++)
        {
            var f = GameObject.CreatePrimitive(PrimitiveType.Cube);
            f.name = name + "_框" + i;
            f.transform.SetParent(pivot.transform, false);
            f.transform.localPosition = frameParts[i].p;
            f.transform.localScale = frameParts[i].s;
            f.GetComponent<Renderer>().sharedMaterial = frameMat;
            UnityEngine.Object.DestroyImmediate(f.GetComponent<Collider>());
        }
        // 门把手（金色小竖条，靠门扇自由端）
        var handle = GameObject.CreatePrimitive(PrimitiveType.Cube);
        handle.name = name + "_把手";
        handle.transform.SetParent(pivot.transform, false);
        handle.transform.localPosition = new Vector3(leafOffsetX + (leafOffsetX < 0f ? -leafW * 0.5f + 0.28f : leafW * 0.5f - 0.28f), leafH * 0.46f, leafT * 0.5f + 0.05f);
        handle.transform.localScale = new Vector3(0.06f, 0.45f, 0.06f);
        handle.GetComponent<Renderer>().sharedMaterial = frameMat;
        UnityEngine.Object.DestroyImmediate(handle.GetComponent<Collider>());
        return pivot.transform;
    }

    /// <summary>SDF 室内文字（世界坐标定位，支持换行与富文本）</summary>
    private static void HallText(string name, string content, Vector3 worldPos, Vector3 euler,
        Color color, float maxW, float maxH, float fontSize = 22f)
    {
        var go = new GameObject(name);
        go.transform.SetParent(_root, false);
        go.transform.position = worldPos;
        go.transform.rotation = Quaternion.Euler(euler);
        var tmp = go.AddComponent<TextMeshPro>();
        tmp.text = content;
        var sdf = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(TmpFontPath);
        if (sdf != null) tmp.font = sdf;
        tmp.fontSize = fontSize;
        tmp.color = color;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TextOverflowModes.Overflow;
        tmp.ForceMeshUpdate();
        var pv = tmp.GetPreferredValues();
        float sc = Mathf.Min(maxW / Mathf.Max(0.01f, pv.x), maxH / Mathf.Max(0.01f, pv.y));
        go.transform.localScale = Vector3.one * sc;
    }

    /// <summary>沿一楼内墙布置一块校史时间轴展板（逻辑坐标，自动镜像）</summary>
    private static void HistoryBoard(bool west, float lz, string content, float floorY)
    {
        float lx = west ? -4.35f : 16.35f;  // 逻辑 X：西/东内墙内侧
        float toward = west ? 1f : -1f;     // 朝室内的逻辑 X 方向
        Box("校史_时间轴框", lx, lz, 0.10f, 4.0f, 1.95f, M("GateGold"), floorY + 0.60f);
        Box("校史_时间轴底", lx + toward * 0.06f, lz, 0.10f, 3.8f, 1.75f, M("HallBoard"), floorY + 0.70f);
        // TMP 正面朝世界 -X(西墙用+90°) / +X(东墙用-90°)，文字不镜像
        Vector3 euler = west ? new Vector3(0f, 90f, 0f) : new Vector3(0f, -90f, 0f);
        HallText("校史_时间轴字", content,
            new Vector3(-(lx + toward * 0.13f), floorY + 1.58f, lz), euler,
            new Color(0.97f, 0.94f, 0.86f, 1f), 3.5f, 1.55f, 20f);
    }

    /// <summary>一楼校史馆室内陈列：主题墙、时间轴展板、展柜与照明（真实校史节点）</summary>
    private static void BuildHistoryExhibit(float cx, float cz, float w, float d, float wallT,
        float hallTop, float plinth, float hx, float hz)
    {
        var gold = M("GateGold");
        var board = M("HallBoard");
        var hallWall = M("HallWall");
        var cab = M("HallCab");

        // 南内墙主题墙：深红底板 + 金色边框 + 金色/白色大字（正面朝北 -Z）
        float sz = cz + d * 0.5f - wallT - 0.10f;
        Box("校史_主题框", cx, sz + 0.05f, 14.6f, 0.10f, 2.75f, gold, hallTop + 0.35f);
        Box("校史_主题板", cx, sz - 0.04f, 14f, 0.14f, 2.5f, board, hallTop + 0.45f);
        HallText("校史_主题标题", "<color=#F5D06A>浙大宁波理工学院</color>\n校史馆 · 建校历史展",
            new Vector3(-cx, hallTop + 2.15f, sz - 0.14f), Vector3.zero,
            new Color(0.97f, 0.94f, 0.86f, 1f), 12.5f, 1.65f, 28f);
        HallText("校史_校训", "明德弘毅 · 开物启新    |    立足宁波 · 依托浙大 · 放眼全球",
            new Vector3(-cx, hallTop + 0.92f, sz - 0.14f), Vector3.zero,
            new Color(0.95f, 0.82f, 0.50f, 1f), 12.5f, 0.45f, 18f);

        // 北内墙门洞西侧前言板（正面朝南 +Z，绕Y 180°）
        float nz = hz + wallT + 0.10f;
        Box("校史_前言板", cx - 5.0f, nz, 8.5f, 0.14f, 1.9f, board, hallTop + 0.65f);
        HallText("校史_前言字", "<color=#F5D06A>前言</color>\n2001年，宁波市人民政府与浙江大学携手创办\n浙江大学宁波理工学院，开启名城名校合作办学新篇。\n廿余载薪火相传，2020年转设为公办本科高校。",
            new Vector3(-(cx - 5.0f), hallTop + 1.62f, nz + 0.12f), new Vector3(0f, 180f, 0f),
            new Color(0.97f, 0.94f, 0.86f, 1f), 7.6f, 1.65f, 18f);

        // 东西两侧内墙时间轴展板（真实校史节点）
        string[] westBoards = {
            "<color=#F5D06A>2001年6月</color>\n宁波市人民政府与浙江大学\n合作创办浙江大学宁波理工学院",
            "<color=#F5D06A>2002年10月</color>\n习近平同志来校调研\n为学校发展把舵定向",
            "<color=#F5D06A>2003年</color>\n教育部函复同意试办\n与浙大联合培养研究生开始招生",
            "<color=#F5D06A>2004年</color>\n实现「千亩校园、万人大学」\n夯实办学基础"
        };
        float[] wz = { 6f, 11.5f, 17f, 22.5f };
        for (int i = 0; i < westBoards.Length; i++) HistoryBoard(true, wz[i], westBoards[i], hallTop);

        string[] eastBoards = {
            "<color=#F5D06A>2012年</color>\n获学士学位授予权\n人才培养迈上新台阶",
            "<color=#F5D06A>2015年</color>\n确定为浙江省首批\n应用型试点示范本科高校",
            "<color=#F5D06A>2020年1月</color>\n经教育部批准转设为公办本科高校\n更名「浙大宁波理工学院」",
            "<color=#F5D06A>2024年</color>\n增列为硕士学位授予单位\n开启研究生自主培养新阶段"
        };
        float[] ez = { 6f, 11.5f, 17f, 22.5f };
        for (int i = 0; i < eastBoards.Length; i++) HistoryBoard(false, ez[i], eastBoards[i], hallTop);

        // 中央玻璃展柜（陈列校史实物/模型，偏离中轴留出通向主题墙的视线），并加碰撞防止穿模
        float[] cabZ = { 10f, 19f };
        float cabX = cx - 3.0f;
        for (int i = 0; i < cabZ.Length; i++)
        {
            float z = cabZ[i];
            Box("校史_展柜座" + i, cabX, z, 2.4f, 1.4f, 0.95f, board, hallTop);
            Box("校史_展柜玻璃" + i, cabX, z, 2.2f, 1.2f, 1.0f, cab, hallTop + 0.95f);
            Box("校史_展柜顶" + i, cabX, z, 2.4f, 1.4f, 0.12f, gold, hallTop + 1.95f);
            Box("校史_展品" + i, cabX, z, 0.8f, 0.8f, 0.6f, gold, hallTop + 1.08f);
            BuildingColliders.Add(new Vector4(-cabX, z, 1.2f, 0.75f));
        }

        // 室内暖光照明（3盏点光源，确保封闭展厅内展板清晰可见）
        float[] lz = { 6f, 14f, 22f };
        for (int i = 0; i < lz.Length; i++)
        {
            var lgo = new GameObject("校史_展厅灯" + i);
            lgo.transform.SetParent(_root, false);
            lgo.transform.position = new Vector3(-cx, plinth - 1.0f, lz[i]);
            var lt = lgo.AddComponent<Light>();
            lt.type = LightType.Point;
            lt.color = new Color(1f, 0.94f, 0.82f);
            lt.intensity = 1.6f;
            lt.range = 18f;
            lt.shadows = LightShadows.None;
        }

        // 校史馆语音导览触发点：进门后中轴空地一个小的白色圆点，站上去自动播报校史讲解
        // 逻辑 (hx, 4.5) = (12.5, 4.5) → 世界 (-12.5, 4.5)，与 CampusWalkthrough.hallGuideCenter 一致
        // 地面高度 hallTop=0.9，圆点紧贴地面；偏离中央玻璃展柜(cabX=3)与两侧时间轴展板，不压展陈
        float dotX = hx, dotZ = 4.5f;
        var dot = Obj("校史馆_语音导览圆点", new Vector3(dotX, hallTop + 0.05f, dotZ), M("AudioDot"), PrimitiveType.Cylinder);
        dot.transform.localScale = new Vector3(1.4f, 0.06f, 1.4f);
        CreateRing("校史馆_语音导览圆点外圈", dotX, dotZ, 0.95f, 0.95f, 0.86f, hallTop + 0.045f, M("AudioDot"), 36);
    }

    private static void BuildScene(bool openScene)
    {
        EnsureDirs();
        InitMaterials();
        ExcludeRects.Clear();
        ExcludeCircles.Clear();
        BuildingRects.Clear();
        FieldRects.Clear();
        PendingStrips.Clear();
        PathSegments.Clear();
        BuildingColliders.Clear();
        ColliderHeightRanges.Clear();
        BridgeRects.Clear();
        StairZones.Clear();
        TreeParts.Clear();
        TreeSpecs.Clear();
        TreePartCounts.Clear();
        AnnexStairZone = Vector4.zero;
        HallFloorZone = Vector4.zero;
        HallFloorHeight = 0f;
        AutoDoorPivotNegX = null;
        AutoDoorPivotPosX = null;
        AutoDoorCenter = Vector2.zero;
        AutoDoorBarrier = Vector4.zero;
        LibAutoDoors.Clear();
        LibraryHallZone = Vector4.zero;
        LibraryFloorBaseY = 0f;
        LibraryFloorStep = 0f;
        LibraryFloorGuideCenters.Clear();
        StairwellZone = Vector4.zero;
        StairwellBaseY = 0f;
        StairwellFloorH = 0f;
        StairwellFloors = 0;
        StairwellRunZ0 = 0f; StairwellRunZ1 = 0f; StairwellDivLogicalX = 0f;
        _riverConflicts = 0;

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.80f, 0.85f, 0.90f);
        RenderSettings.fog = false;

        _root = new GameObject("浙大宁波理工学院_3D校园").transform;

        // ---------- 光照 ----------
        var lightGo = new GameObject("太阳光");
        var light = lightGo.AddComponent<Light>();
        light.type = LightType.Directional;
        light.color = new Color(1f, 0.97f, 0.90f);
        light.intensity = 1.3f;
        light.shadows = LightShadows.Soft;
        lightGo.transform.rotation = Quaternion.Euler(52f, -35f, 0f);

        // ---------- 地面（除草地/河流外整体铺石砖） ----------
        var ground = Obj("校园地面", new Vector3(0f, -0.15f, 0f), M("GroundPave"), PrimitiveType.Cube);
        ground.transform.localScale = new Vector3(620f, 0.3f, 520f);

        // 图书馆四周草地：去掉图书馆南北面的多余草坪，仅保留西侧草地边框（X∈[-49,-36], Z∈[-4,32]）
        var libLawn = Obj("图书馆四周草地", new Vector3(-42.5f, 0.0f, 14f), M("LawnGrass"), PrimitiveType.Cube);
        libLawn.transform.localScale = new Vector3(13f, 0.06f, 36f);

        // ---------- 一整条连贯河道（河岸 + 水面） ----------
        CreateRibbon("河道_岸", RiverPath, RiverWidth + 3.0f, 0.015f, M("WaterBank"));
        CreateRibbon("河道_水", RiverPath, RiverWidth, 0.045f, M("Water"));
        // 西北角小湖（与河道相连）
        var pond = Obj("西侧水塘", new Vector3(-98f, 0.045f, -46f), M("Water"), PrimitiveType.Cylinder);
        pond.transform.localScale = new Vector3(14f, 0.05f, 7f);
        ExcludeCircle(-98f, -46f, 8f);

        // ---------- 方正道路网 ----------
        // 东西向主干道（延至河边接跨河桥）
        Road(-100f, -10f, 74f, -10f, 6.5f);
        Road(-100f, 22f, 55f, 22f, 6.5f);
        Road(-98f, -34f, 30f, -34f, 5.5f);
        // 南北向主干道
        Road(-34f, -36f, -34f, 72f, 6f);
        Road(6f, -36f, 6f, 72f, 6f);
        // 东侧（河以东）路网：三期宿舍区、生活区、南门连接路
        Road(70f, -50f, 70f, -28f, 5f);
        Road(68f, 22f, 68f, 84f, 5f);
        Road(80f, -10f, 102f, -10f, 6f);
        Road(64f, 22f, 102f, 22f, 6f);
        // 西门连接
        Road(-104f, 6f, -34f, 6f, 5f);
        // 跨河桥（连接东西主干道）
        Bridge("中桥", 78f, -10f, 13f, 4.5f);
        Bridge("南桥", 59f, 22f, 13f, 4.5f);
        // 操场—体育馆之间的南北向跨河桥（缩短至 15m：Z∈[-45,-30]，桥头恰好搭接沿河_北岸与
        // 沿河_内侧北岸两条人行道，使两条人行道经桥面连成一体，不再因桥过长而被隔开）
        BridgeNS("操场体育馆桥", 30f, -37.5f, 8f, 15f);
        // 靠北两条南北向穿河人行道改成的桥（与操场体育馆桥同款：桥面+两侧栏杆+桥面通行区，替换原直接铺在河面的石板）
        BridgeNS("西环_西_跨河桥", -98f, -48.5f, 4.0f, 13f);
        BridgeNS("西环_东_跨河桥", -30f, -46.4f, 4.0f, 13f);
        // 南门左侧（河西岸）跨河桥：连接西环_南/沿河_内侧东岸与东岸南门东横，使南门西侧人行道经桥通向南门
        Bridge("南门西_跨河桥", 52f, 76f, 16f, 4.5f);

        // ================= 西北教学区 =================
        Building("学术交流中心", -46f, -28f, 18f, 9f, 7f, "WallWhite", "RoofGrey", true, true);
        Building("通用实验楼", -76f, -30f, 24f, 8f, 10f, "WallWhite", "RoofGrey", true, false);
        Building("石麟大楼", -22f, -30f, 17f, 10f, 12f, "WallWhite", "RoofGrey", true, true);
        // 删除「可珍讲堂」蓝顶小楼（用户要求删去操场上方蓝色顶建筑）
        Building("行政楼", -90f, -12f, 11f, 9f, 8f, "WallWhite", "RoofRed", true, true);

        // 北教学楼群 NA~NF：3 排 × 2 列，方正分隔
        string[] nCodes = { "NA", "ND", "NC", "NE", "NB", "NF" };
        float[] nx = { -72f, -44f, -72f, -44f, -72f, -44f };
        float[] nz = { -18f, -18f, -7f, -7f, 4f, 4f };
        for (int i = 0; i < 6; i++)
            Building("北教学楼_" + nCodes[i], nx[i], nz[i], 24f, 7f, 11f, "WallWhite", "RoofGrey", true, false);
        // 移除北教学楼连廊，保持楼间通道畅通可穿行

        // ================= 中北宿舍与体育馆 =================
        // 北门红墙建筑（两栋红楼）往西平移一个楼位（ΔX=-21m：A -20→-41、B 1→-20），让出楼前空间铺设人行道
        Building("四期学生宿舍A", -41f, -68f, 17f, 12f, 22f, "WallRedDorm", "RoofRed");
        Building("四期学生宿舍B", -20f, -68f, 17f, 12f, 22f, "WallRedDorm", "RoofRed");

        // 体育馆（放大一倍 R=19；外圆→乒乓桌环带→圆形走廊→内圆墙门洞→中央球场）
        float gymX = 34f, gymZ = -68f;
        BuildGymnasium(gymX, gymZ);

        Building("云创", 84f, -60f, 11f, 8f, 9f, "WallBlue", "RoofBlue", true, true); // 往北移(Z -52→-60)
        // 东门偏北第一座桥（中桥 78,-10）桥头东侧宿舍向后（东）移，让出下桥人行道
        Building("三期学生宿舍A", 96f, -47.5f, 12f, 11f, 20f, "WallBeige", "RoofGrey"); // 回原列(96)纯向北移3.5m(Z -44→-47.5)，与地铁站留0.5m缓冲不穿模
        Building("三期学生宿舍B", 102f, -25f, 12f, 11f, 20f, "WallBeige", "RoofGrey"); // 向东移(X 96→102)
        Building("南高教园区地铁站", 98f, -64f, 8f, 5f, 3.5f, "GateRed", null, false, false); // 往北移(Z -56→-64)，与云创(84,-60)并排

        // ================= 运动区（按参考图重建：标准操场 + 看台 + 东侧球场）=================
        float trackX = 14f, trackZ = -14f;
        BuildMainField(trackX, trackZ);

        // 白色长条看台/体育楼（操场西侧，参考图左侧白色建筑，沿南北向）
        Building("操场_看台楼", -12f, -14f, 5f, 22f, 5.5f, "WallWhite", "RoofGrey", true, false);

        // 篮球场 2×2 移至操场东侧空地（不再压在跑道上，位于操场与河流之间）
        float bcX = 42f, bcZ = -10f;
        CheckRiver("篮球场区", bcX, bcZ, 12f);
        for (int i = 0; i < 2; i++)
            for (int j = 0; j < 2; j++)
                Court("篮球场", bcX + (i - 0.5f) * 9f, bcZ + (j - 0.5f) * 10f, 8f, 9f, "CourtGreen", true);
        Exclude(bcX, bcZ, 20f, 22f);

        // ================= 园林 =================
        // 删除原「兰园」圆形花坛（校史馆门前带白色基座+雕塑的绿色圆形物体），校史馆前不再有圆形绿地
        Garden("随园", -34f, 40f, 7f, 6f); // 让出图书馆南侧东西大台阶
        // 靠南球场（网球场 3×2，逻辑 10,46）西侧人行道：从图书馆环道南(Z=29.5)贯通至西环_南(Z=76)，
        // 中段绕开「实习工厂」(X∈[-28,-8],Z∈[57,67])东侧通道(X≈-6.5)，全程不中断、不压建筑/围栏
        PedPath("随园_网球场人行道_北", -9f, 29.5f, -9f, 52f, 3.2f);
        PedPolyline("随园_网球场人行道_绕工厂", new[]
        {
            new Vector2(-9f, 52f), new Vector2(-6.5f, 55f),
            new Vector2(-6.5f, 69f), new Vector2(-9f, 72f)
        }, 2.1f);
        PedPath("随园_网球场人行道_南", -9f, 72f, -9f, 76f, 3.2f);

        // ================= 中心区：图书馆（前广场空地 + 四周环绕人行道，按真实照片重建）=================
        float libX = 6f, libZ = 14f; // 东移至学校几何中心（围墙中心 X≈9），东西两侧大台阶
        LibraryBuilding(libX, libZ);

        // 图书馆前整片空地（浅色铺装取代原草地，顶面 0.065 > 草地 0.03，不闪动）
        // 逻辑范围 X∈[-36,26], Z∈[-2,34]：东接露天广场西缘(26)、北避看台楼(-3)、南接随园(34)、西留草地边框
        // 延后到全部建筑/场地登记完之后按占地裁剪生成，绝不压在建筑下面
        // 图书馆四周环绕人行道（深炭灰石板，四角严丝合缝，可绕行至东西主门与北校史馆门）
        // 图书馆北门（校史馆门，X=12.5、台阶朝北到 Z=-0.5）前的横向通道：贴台阶外沿 Z=-0.6 贯通，
        // 占据台阶外缘(-0.5)与跑道南缘(-1.5)之间 1.0m 空隙，北缘嵌进台阶被台阶盖住、南缘贴跑道不压，
        // 豁免操场占地包围盒裁剪，西接环道西、东接环道东，不再半路中断
        PedPath("图书馆_环道北", -15f, -0.6f, 26f, -0.6f, 1.8f, true);
        // 图书馆_环道西(世界X=15)北端拐角：在看台楼与北教学楼群两栋灰顶建筑之间向东(世界+X)拐过去，
        // 顺接「图书馆_环道北」并贯通至「西环_东」(世界X=30)，使深灰人行道在拐角处连续拐弯不中断
        PedPath("图书馆_环道北_东延拐角", -30f, -1.2f, -15f, -1.2f, 3.4f, true);
        PedPath("图书馆_环道南", -15f, 29.5f, 26f, 29.5f, 3.4f);
        PedPath("图书馆_环道西", -15f, -1.8f, -15f, 27.8f, 3.4f);
        // 环道东改在圆形露台(露天广场 X∈[26,50])西缘外侧 X=24.9、宽 1.8，与露台不重叠、也不压东台阶(X≤24)
        PedPath("图书馆_环道东", 24.9f, -1.8f, 24.9f, 27.8f, 1.8f);
        Exclude(-5f, 16f, 62f, 36f); // 空地与人行道范围内不生树

        // 露天广场
        float plazaX = 38f, plazaZ = 14f; // 随图书馆东移，避开东台阶（X∈[17,24]），留 2m 间隙
        var pl = Obj("露天广场", new Vector3(plazaX, 0.07f, plazaZ), M("Plaza"), PrimitiveType.Cylinder);
        pl.transform.localScale = new Vector3(24f, 0.08f, 18f);
        var stage = Obj("露天广场_舞台", new Vector3(plazaX + 5f, 0.5f, plazaZ - 2f), M("AccentPurple"), PrimitiveType.Cylinder);
        stage.transform.localScale = new Vector3(11f, 0.8f, 7f);
        ExcludeCircle(plazaX, plazaZ, 12f);

        // 大学生活动中心（位于河湾南侧，与北侧三期宿舍隔着河流）
        // 大学生活动中心A 往东退一个楼位（90→106，东缘113 距东门内侧南北主干道西缘114.3 留1.3m 不压路）
        Building("大学生活动中心A", 106f, -2f, 14f, 12f, 13f, "WallBeige", "RoofGrey", true, true); // 往北再移一点(Z 0→-2)
        Building("大学生活动中心B", 88f, 8f, 13f, 11f, 12f, "WallBeige", "RoofGrey", true, false); // 往西北移(X 96→88, Z 16→8)

        // 开物园餐厅（河东侧）；按用户要求删除原「开物园餐厅_红圈」红色高亮圆环
        float dinX = 77f, dinZ = 28f;
        CheckRiver("开物园餐厅", dinX, dinZ, 7f);
        Building("开物园餐厅", dinX, dinZ, 14f, 11f, 10f, "WallBeige", "RoofRed", true, true);

        // 二期学生宿舍（河以东，两栋之间留出通道给东门人行道）
        // 二期学生宿舍A 往东退让(X 97→104)，让出原红圈东面空间，东缘110距东围墙121留11m不压模
        Building("二期学生宿舍A", 104f, 29f, 12f, 11f, 19f, "WallBeige", "RoofGrey");
        Building("二期学生宿舍B", 97f, 49f, 11f, 11f, 19f, "WallBeige", "RoofGrey");

        // ================= 西南教学区 =================
        Building("南教学楼_SA", -88f, 50f, 7f, 30f, 13f, "WallWhite", "RoofGrey");
        Building("南教学楼_SB", -62f, 35f, 40f, 7f, 13f, "WallWhite", "RoofGrey");
        Building("南教学楼_SC", -36f, 50f, 7f, 30f, 13f, "WallWhite", "RoofGrey");
        Building("南教学楼_SD", -62f, 65f, 40f, 7f, 13f, "WallWhite", "RoofGrey");
        Building("南教学楼_SF", -62f, 48f, 24f, 6f, 13f, "WallWhite", "RoofGrey");
        Building("南教学楼_SE", -62f, 58f, 24f, 6f, 13f, "WallWhite", "RoofGrey");

        Building("实习工厂", -18f, 62f, 20f, 10f, 8.5f, "WallWhite", "RoofGrey", true, true);
        Building("实习工厂_附楼", -18f, 53f, 12f, 6f, 6f, "WallWhite", "RoofGrey", true, false);

        // 网球场 3×2（新宿舍A/B 北方，四周铁艺围栏围起，南北各留 4m 入口）
        float tcX = 10f, tcZ = 46f;
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 2; j++)
                Court("网球场", tcX + (i - 1) * 9f, tcZ + (j - 0.5f) * 10f, 8f, 9f, "CourtBlue", false);
        CourtEnclosure("网球场围栏", tcX, tcZ, 30f, 23f);
        // 整个围栏占地登记为场地：把纵穿网球场的南北主干道残段裁在围栏外，栏杆柱不再压路穿模
        FieldRects.Add(new Rect(tcX - 15.3f, tcZ - 11.8f, 30.6f, 23.6f));
        Exclude(tcX, tcZ, 35f, 28f); // 围栏四周留足缓冲，树冠不贴/不压栏杆

        // 新宿舍楼（与四期学生宿舍同一建模：两栋红砖宿舍楼；南移让出楼前与球场围栏间距，栏杆不贴楼穿模）
        Building("新宿舍A", 4f, 69f, 15f, 11f, 22f, "WallRedDorm", "RoofRed");
        Building("新宿舍B", 22f, 69f, 15f, 11f, 22f, "WallRedDorm", "RoofRed");

        Building("浙江大学宁波研究院", 38f, 58f, 16f, 10f, 9f, "WallBlue", "RoofGrey", true, true); // 西移2m让出贴河走廊

        // ================= 东南生活区（河以东）=================
        Building("弘毅园餐厅", 75f, 48f, 16f, 10f, 9f, "WallWhite", "RoofGrey", true, true);
        // 一期学生宿舍、弘毅园餐厅与二期学生宿舍之间的南北人行道走廊（贯通至一期宿舍）
        // 北端由 Z=69 延至 Z=76，与「南门东横」(Z=76)相接，补上南门右侧断开的人行道（一期宿舍A/B 之间通道，不压建筑）
        PedPath("弘毅园_二期宿舍人行道", 87f, 23.5f, 87f, 76f, 5.0f);
        Building("一期学生宿舍A", 75f, 64f, 17f, 10f, 11f, "WallBlue", "RoofBlue");
        Building("一期学生宿舍B", 99f, 64f, 15f, 10f, 11f, "WallBlue", "RoofBlue");
        // 从生活区走廊沿两栋米黄二期宿舍之间向东直通东门（人行道出口即东门，位置偏上）
        PedPath("生活区_东门人行道", 87f, 38f, 120f, 38f, 3.5f);
        // 东门内侧南北通向主干道（逻辑 X=116，贴东围墙 X=121 内侧、距门柱 X=120 约 1.5m，不压建筑/河流）：
        // 纵贯东门内侧无建筑走廊，把东门附近所有中断的人行道端点串成一张连通路网
        PedPath("东门_南北主干道", 116f, -10f, 116f, 76f, 3.4f);
        // 北端接「中桥_东下桥人行道」东端(100,-10)，收口于中桥下桥路段，不新增悬空端点
        PedPath("东门_南北主干道_北接中桥", 100f, -10f, 116f, -10f, 3.4f);
        // 中段接「东南楼群_横2」东端(108,46)
        PedPath("东门_南北主干道_接横2", 108f, 46f, 116f, 46f, 3.0f);
        // 南端 Z=76 与「南门东横」东端(118,76)交叉接通；Z=38 与「生活区_东门人行道」十字交叉直抵东门

        // ================= 外围整体围栏 + 校门 =================
        BuildFence();
        WestGate(-103f, 6f);
        Gate("北门", 64f, -96f, true);   // 随北墙整体后推至 Z=-96，东移避开体育馆（体育馆 X∈[15,53]）
        Gate("北门_西", -68.5f, -96f, true); // 北面红楼西方新开北门，中心 X=-68.5，门洞 X∈[-75.5,-61.5]
        Gate("东门", 120f, 38f, false);
        Gate("南门", 68f, 84f, true);

        // ================= 按俯视图灰色规划线补充人行道（深灰石板，统一 Footpath 材质，不压河/不压建筑）=================
        // 北门红墙建筑（四期宿舍A/B）东侧人行道（体育馆西缘 15、台阶 14.2，路带贴宿舍B东缘 9.5 与体育馆之间通道，X=12 不压模）
        PedPath("四期宿舍_东侧人行道", 12f, -74f, 12f, -56f, 3.0f);
        // 红楼东侧人行道南端接楼前沿河_北岸折点(13,-47.9)，使东面人行道与楼前路连成一体
        PedPath("四期宿舍_东侧接沿河", 12f, -56f, 13f, -47.9f, 3.0f);
        // 体育馆放大后南缘 -49，沿河_北岸折线(13,-47.9)→(24,-46.5)→(35,-46.5) 已贴南门洞正前方贯通，
        // 并经「四期宿舍_东侧接沿河」连到宿舍，原 Z=-55.8 横道落在馆内，故删除避免压模
        // 体育馆出来向东（沿河_北岸东端 71.4,-27.4）接前方「三期宿舍_西侧人行道」(X=88, Z∈[-44,-10])，
        // 横接 (71.4,-27.4)→(88,-27.4) 全程在河湾北侧、不跨河不压建筑，贯通体育馆→中桥→东门路网
        PedPath("体育馆东出_接三期宿舍西侧", 71.4f, -27.4f, 88f, -27.4f, 3.0f);
        // 红楼西新北门(-68.5,-96)进校道：从门洞向南在沿河_北岸(-68.5,-55.19)截断接通，贯通北门与沿河人行道
        PedPath("北门_西_进校道", -68.5f, -96f, -68.5f, -55.19f, 3.2f);
        // 东门偏北第一座桥（中桥 78,-10）下桥人行道：桥东端接三期宿舍区、桥西端接校园路网
        PedPath("中桥_东下桥人行道", 85f, -10f, 100f, -10f, 3.4f);
        PedPath("中桥_西接人行道", 48f, -10f, 72f, -10f, 3.4f);
        PedPath("三期宿舍_西侧人行道", 88f, -10f, 88f, -44f, 3.0f);
        // 东北方通向蓝房子（云创 84,-52）的人行道延伸至北门(64,-96)：由三期宿舍西侧路北端(88,-44)出发，
        // 向西绕开云创南缘、沿云创西侧空地北上，最后正对北门门洞(X∈[59.8,68.2])接入，不压建筑/北墙
        PedPolyline("北门_东进校道", new[]
        {
            new Vector2(88f, -44f), new Vector2(74f, -44f),
            new Vector2(74f, -93f), new Vector2(64f, -93f), new Vector2(64f, -96f)
        }, 3.0f);
        // 南桥（59,22）两端下桥人行道（西接西端收至露台东缘外 X=50，不压圆形露台）
        PedPath("南桥_东接人行道", 66f, 22f, 84f, 22f, 3.4f);
        PedPath("南桥_西接人行道", 50f, 22f, 54f, 22f, 3.4f);
        // 图书馆东门人行道沿圆形露台(露天广场)外缘绕行建模，与露台保持间隙不叠在一起；
        // 半轴(14.3,11.3) 中心(38,14)，西端接环道东(X=25)，东南端接南桥西接(X=50,22)，贯通东门→南桥
        PedPolyline("露天广场_环周人行道", new[]
        {
            new Vector2(25.62f, 8.35f), new Vector2(27.46f, 6.37f), new Vector2(29.80f, 4.74f),
            new Vector2(32.53f, 3.56f), new Vector2(35.52f, 2.87f), new Vector2(38.62f, 2.71f),
            new Vector2(41.70f, 3.09f), new Vector2(44.60f, 3.98f), new Vector2(47.19f, 5.34f),
            new Vector2(49.34f, 7.12f), new Vector2(50.96f, 9.22f), new Vector2(51.96f, 11.55f),
            new Vector2(52.30f, 14.00f), new Vector2(51.96f, 16.45f), new Vector2(50.96f, 18.78f),
            new Vector2(49.34f, 20.88f), new Vector2(47.19f, 22.66f), new Vector2(44.60f, 24.02f),
            new Vector2(41.70f, 24.91f), new Vector2(38.62f, 25.29f), new Vector2(35.52f, 25.13f),
            new Vector2(32.53f, 24.44f), new Vector2(29.80f, 23.26f), new Vector2(27.46f, 21.63f),
            new Vector2(25.62f, 19.65f)
        }, 2.4f);
        // ---- 图书馆西到西门：围成一圈的环形人行道 + 一条笔直直达图书馆西门的横贯道（用户要求）----
        // 环形（围城圆圈）：西内侧 + 北内侧(沿河，红楼西侧沿河) + 东内侧 + 南内侧，围住西侧教学区一圈
        // 靠北穿河处改由「西环_西_跨河桥」「西环_东_跨河桥」承担，石板路从桥南端起接续，不再压河
        PedPath("西环_西", -98f, -42f, -98f, 76f, 3.0f);
        PedPath("西环_东", -30f, -39.9f, -30f, 76f, 3.0f);
        PedPath("西环_南", -98f, 76f, 44f, 76f, 3.0f);
        // 中间一条笔直横贯道：从西门一直通到图书馆西大台阶(X=-12)，正对图书馆西门洞 Z=14
        PedPath("西环_笔直横道", -98f, 14f, -12f, 14f, 3.2f);
        // 图书馆门口笔直横道(Z=14)两侧的绿色草地条带：紧贴人行道外缘(Z=12.4 / 15.6)，
        // 分段避开垂直相交的南北道路(逻辑X=-15/-30/-34/-98 → 世界X=15/30/34/98)，不压建筑与河流
        // 世界 X∈[16.7,28.5] 段（逻辑 X∈[-28.5,-16.7]）
        Box("笔直道旁草地_北1", -22.6f, 10.65f, 11.8f, 3.5f, 0.035f, M("LawnGrass"), 0.015f);
        Box("笔直道旁草地_南1", -22.6f, 17.35f, 11.8f, 3.5f, 0.035f, M("LawnGrass"), 0.015f);
        // 世界 X∈[38,96.5] 段（逻辑 X∈[-96.5,-38]），与主干道(X=34±3)留足间隙
        Box("笔直道旁草地_北2", -67.25f, 10.65f, 58.5f, 3.5f, 0.035f, M("LawnGrass"), 0.015f);
        Box("笔直道旁草地_南2", -67.25f, 17.35f, 58.5f, 3.5f, 0.035f, M("LawnGrass"), 0.015f);
        PedPath("人行道_操场西", -2f, -34f, -2f, 4f, 3.0f);

        // ============ 沿河人行道：严格贴着河流弯曲走（路边缘距河心 >3.5m，不压水面）============
        // 北岸贴河折线：红楼西(西环_西) → 中桥西，逐点跟随河流北岸（红楼西侧与前方均沿此贴河通行，取代原沿北墙直线）
        PedPolyline("沿河_北岸", new[]
        {
            new Vector2(-98.0f, -54.7f), new Vector2(-94.0f, -55.1f), new Vector2(-90.0f, -55.6f),
            new Vector2(-86.0f, -56.0f), new Vector2(-82.0f, -56.1f), new Vector2(-78.0f, -55.8f),
            new Vector2(-74.0f, -55.5f), new Vector2(-70.0f, -55.3f), new Vector2(-66.0f, -55.0f),
            new Vector2(-62.0f, -54.7f), new Vector2(-58.0f, -54.5f), new Vector2(-54.0f, -54.2f),
            new Vector2(-50.0f, -53.9f), new Vector2(-46.0f, -53.7f), new Vector2(-42.0f, -53.4f),
            new Vector2(-38.0f, -53.1f), new Vector2(-34.0f, -52.9f), new Vector2(-30.0f, -52.6f),
            new Vector2(-23.5f, -52.2f), new Vector2(-11.3f, -51.2f), new Vector2(0.9f, -49.9f),
            new Vector2(13.0f, -47.9f), new Vector2(20.0f, -47.3f),
            new Vector2(24.0f, -46.5f), new Vector2(35.0f, -46.5f), new Vector2(40.0f, -42.5f),
            new Vector2(46.2f, -38.1f), new Vector2(55.5f, -34.3f), new Vector2(65.0f, -30.3f),
            new Vector2(71.4f, -27.4f)
        }, 3.0f);
        // 东岸贴河折线：中桥东 → 南门，逐点跟随河流东岸
        PedPolyline("沿河_东岸", new[]
        {
            // 起点先北延至中桥_东下桥人行道(Z=-10)，与中桥严丝合缝、不留细缝
            new Vector2(86.1f, -10.0f), new Vector2(86.1f, -13.3f), new Vector2(84.1f, -6.2f), new Vector2(81.0f, 0.1f),
            new Vector2(77.4f, 6.0f), new Vector2(73.5f, 11.2f), new Vector2(69.6f, 16.4f),
            new Vector2(66.9f, 21.9f), new Vector2(65.0f, 28.0f), new Vector2(63.2f, 34.2f),
            new Vector2(62.0f, 40.2f), new Vector2(61.5f, 46.4f), new Vector2(60.5f, 55.6f),
            new Vector2(59.4f, 65.2f), new Vector2(58.3f, 75.0f), new Vector2(56.8f, 84.7f)
        }, 3.0f);
        // ===== 河的另一侧（内侧/靠图书馆操场一侧）沿河人行道：贴河弯曲，边缘距河心 >3.5m 不压水面 =====
        // 内侧北岸折线：红楼西 → 中桥北西，逐点跟随河流南岸（内侧）
        PedPolyline("沿河_内侧北岸", new[]
        {
            new Vector2(-98.0f, -42.3f), new Vector2(-95.4f, -42.9f), new Vector2(-91.4f, -43.4f),
            new Vector2(-87.4f, -43.8f), new Vector2(-80.1f, -43.9f), new Vector2(-75.8f, -43.6f),
            new Vector2(-71.5f, -43.4f), new Vector2(-67.2f, -43.1f), new Vector2(-63.0f, -42.8f),
            new Vector2(-58.7f, -42.5f), new Vector2(-54.4f, -42.2f), new Vector2(-50.1f, -41.9f),
            new Vector2(-45.8f, -41.6f), new Vector2(-41.5f, -41.4f), new Vector2(-37.2f, -41.1f),
            new Vector2(-33.0f, -40.8f), new Vector2(-28.7f, -40.5f), new Vector2(-24.6f, -40.2f),
            new Vector2(-20.3f, -39.8f), new Vector2(-16.0f, -39.4f), new Vector2(-11.7f, -38.9f),
            new Vector2(-7.4f, -38.5f), new Vector2(-3.1f, -38.1f), new Vector2(1.1f, -37.7f),
            new Vector2(9.0f, -36.3f), new Vector2(13.4f, -35.3f), new Vector2(17.7f, -34.3f),
            new Vector2(22.0f, -33.3f), new Vector2(24.0f, -30.6f),
            new Vector2(26.0f, -28.5f), new Vector2(35.0f, -28.5f), new Vector2(38.9f, -28.1f),
            new Vector2(43.4f, -26.3f), new Vector2(47.6f, -24.7f),
            new Vector2(52.1f, -22.7f), new Vector2(56.6f, -20.7f), new Vector2(61.1f, -18.7f),
            // 沿河湾继续向东延伸，接前方「中桥_西接人行道」(Z=-10)，使河内侧这条与刚补的北侧路一样贯通连成一条
            new Vector2(64.5f, -15.5f), new Vector2(68.0f, -12.8f), new Vector2(70.0f, -10.0f)
        }, 3.0f);
        // 内侧东岸折线：中桥南西 → 南门西，逐点跟随河流西岸（内侧）
        PedPolyline("沿河_内侧东岸", new[]
        {
            // 起点北延至中桥(Z=-10)，与「中桥_西接人行道」及「沿河_内侧北岸」终点对接，贯通连成一条
            new Vector2(70.0f, -10.0f), new Vector2(69.4f, -3.5f), new Vector2(67.0f, -0.3f), new Vector2(62.2f, 6.1f),
            new Vector2(56.4f, 14.3f), new Vector2(55.2f, 18.3f), new Vector2(54.0f, 22.3f),
            new Vector2(52.8f, 26.3f), new Vector2(51.6f, 30.3f), new Vector2(50.2f, 35.5f),
            new Vector2(49.8f, 39.9f), new Vector2(49.4f, 44.3f), new Vector2(49.0f, 48.7f),
            new Vector2(48.6f, 53.1f), new Vector2(48.2f, 57.3f), new Vector2(47.7f, 61.7f),
            new Vector2(47.2f, 66.0f), new Vector2(46.7f, 70.3f), new Vector2(46.2f, 74.7f),
            new Vector2(45.7f, 79.0f), new Vector2(45.2f, 83.3f)
        }, 3.0f);
        // 东南楼群间纵/横通道（靠近南门与东门的生活区）
        PedPath("东南楼群_纵线", 98f, 11f, 98f, 49f, 3.0f);
        PedPath("东南楼群_横2", 90f, 46f, 108f, 46f, 3.0f);
        // 南门人行道改变方向：东段保持东西向，西端由 (68,76) 拐向南、正对南门(68,84)门洞，最后通向南门
        PedPolyline("南门东横", new[]
        {
            new Vector2(118f, 76f), new Vector2(96f, 76f), new Vector2(80f, 76f),
            new Vector2(68f, 76f), new Vector2(68f, 80f), new Vector2(68f, 84f)
        }, 3.0f);
        // 南门西_跨河桥东端(60,76)接南门东横拐点(68,76)，贯通河西岸人行道→桥→南门
        PedPath("南门西_桥东接南门人行道", 60f, 76f, 68f, 76f, 3.0f);
        // 图书馆环道南西段缺口补齐
        PedPath("图书馆环道南_西补", -34f, 29.5f, -15f, 29.5f, 3.0f);
        // 关键通道附近不生树，避免树压人行道
        Exclude(85f, -10f, 20f, 6f);
        Exclude(88f, -27f, 6f, 36f);
        Exclude(-9f, -56f, 50f, 6f);

        // 全部建筑/校门/场地登记完后，统一按占地裁剪生成石板路带与图书馆前空地（绝不压在建筑下面）
        FlushStrips();
        ClippedRect("图书馆前空地", -36f, -2f, 26f, 34f, 0.035f, 0.03f, "Plaza");

        // ================= 路灯 =================
        for (float x = -92f; x <= 36f; x += 24f) { Lamp("路灯", x, -12.5f); Lamp("路灯", x, 24.5f); }
        for (float z = -30f; z <= 66f; z += 24f) { Lamp("路灯", -36.5f, z); Lamp("路灯", 8.5f, z); }

        // 蓝色指示牌（5 个，分布校园各处指向著名建筑；登记排除圆避免树压牌）
        BuildBlueSigns();

        // ================= 树木散布（避开建筑、道路、河道、场地；建筑间减少、北门入口留空）=================
        // 北门入口前后留空，避免树挡住门洞与进出通道（含红楼西新北门）
        Exclude(64f, -96f, 22f, 24f);
        Exclude(-68.5f, -96f, 18f, 24f);
        Exclude(-68.5f, -75.8f, 9f, 42f); // 新北门进校道两侧不生树
        UnityEngine.Random.InitState(20261222);
        int planted = 0, tries = 0;
        while (planted < 48 && tries < 5000)
        {
            tries++;
            float x = UnityEngine.Random.Range(-100f, 118f);
            float z = UnityEngine.Random.Range(-93f, 81f);
            // 与四周围墙保持距离，树冠不穿过墙体
            if (Mathf.Abs(x + 103f) < 3.2f || Mathf.Abs(x - 121f) < 3.2f ||
                Mathf.Abs(z + 96f) < 3.2f || Mathf.Abs(z - 84f) < 3.2f) continue;
            if (DistToRiver(x, z) < RiverWidth * 0.5f + 2.5f) continue;
            bool blocked = false;
            foreach (var r in ExcludeRects)
                if (x > r.xMin && x < r.xMax && z > r.yMin && z < r.yMax) { blocked = true; break; }
            if (blocked) continue;
            for (int i = 0; i < ExcludeCircles.Count; i++)
                if (Vector2.Distance(new Vector2(x, z), new Vector2(ExcludeCircles[i].x, ExcludeCircles[i].y)) < ExcludeCircles[i].z) { blocked = true; break; }
            if (blocked) continue;
            // 与建筑保持 3.2m 缓冲，避免树挤在楼间通道
            foreach (var br in BuildingRects)
            {
                float dx = Mathf.Max(Mathf.Max(br.xMin - x, 0f), x - br.xMax);
                float dz = Mathf.Max(Mathf.Max(br.yMin - z, 0f), z - br.yMax);
                if (dx * dx + dz * dz < 3.2f * 3.2f) { blocked = true; break; }
            }
            if (blocked) continue;
            if (Mathf.Abs(z + 10f) < 4.5f || Mathf.Abs(z - 22f) < 4.5f || Mathf.Abs(x + 34f) < 4.5f || Mathf.Abs(x - 6f) < 4.5f) continue;
            float treeScale = UnityEngine.Random.Range(0.75f, 1.25f);
            // 保持删除「1号北边原树」(逻辑 93.95,-83.72)：按用户要求该树不恢复
            if (Vector2.Distance(new Vector2(x, z), new Vector2(93.95f, -83.72f)) < 1.5f) continue;
            // 树冠不压在任何人行道上（人行道两端允许，中段禁止）
            if (TreeOnPath(x, z, 1.25f * treeScale)) continue;
            Tree(x, z, treeScale, planted);
            planted++;
        }

        // 图书馆碰撞盒已在 LibraryBuilding 内按新尺寸登记；体育馆圆弧分段碰撞已在 BuildGymnasium 内登记

        // 所有建筑/围墙/场地/围栏就绪后，统一清理落在建筑占地内（含树冠）的树木与灌木
        PruneTreesInsideBuildings();
        int aliveTrees = 0;
        for (int i = 0; i < TreeParts.Count; i++)
            if (TreeParts[i] != null && TreeParts[i].name == "树干") aliveTrees++;

        // ================= 俯视相机（用于编辑预览）=================
        var camGo = new GameObject("俯视相机");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.90f, 0.88f, 0.74f);
        cam.fieldOfView = 44f;
        cam.nearClipPlane = 1f;
        cam.farClipPlane = 800f;
        camGo.transform.position = _camPos;
        camGo.transform.LookAt(new Vector3(0f, 0f, 2f));
        camGo.tag = "MainCamera";

        // ================= 第一人称漫游系统 =================
        BuildWalkthrough(cam);

        // ---------- 保存 ----------
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        if (openScene) EditorSceneManager.OpenScene(ScenePath);
        Debug.Log("[CampusSceneBuilder] 校园3D场景已生成: " + ScenePath + " (树木 " + aliveTrees + " 棵, 压河冲突 " + _riverConflicts + ")");
        EditorApplication.delayCall += RenderPreview;
    }

    private static Canvas CreateCanvas(string name, int sortingOrder)
    {
        var go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var c = go.GetComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay;
        c.sortingOrder = sortingOrder;
        var cs = go.GetComponent<CanvasScaler>();
        cs.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        cs.referenceResolution = new Vector2(1280f, 720f);
        return c;
    }

    private static void Stretch(Transform t)
    {
        var r = t.GetComponent<RectTransform>();
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = Vector2.zero;
        r.offsetMax = Vector2.zero;
    }

    // 生成/加载 高分辨率 SDF 中文字体：任意缩放都锐利清晰，彻底解决动态字体发虚 (v11)
    private static TMP_FontAsset EnsureTmpFont()
    {
        var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(TmpFontPath);
        if (existing != null && existing.characterTable != null && existing.characterTable.Count > 0)
        {
            // 已有资产：补齐新增界面字符（如图书馆楼层选择），并标脏保存
            const string extraChars =
                "浙大宁波理工学院·3D校园点击「开始漫游」后，视角将从西门进入校园" +
                "WASD/方向键：移动鼠标或Q/E转向Shift加速R返回西门Esc释放鼠标" +
                "图书馆选择楼层一个白格代表共继续漫游楼梯厅自动门退出直达按呼出" +
                "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz " +
                " .,:;!?()[]/-·：、，。";
            existing.TryAddCharacters(extraChars, true);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssets();
            return existing;
        }
        if (existing != null) AssetDatabase.DeleteAsset(TmpFontPath);
        // 确保 TMP 核心资源（SDF shader / TMP Settings）已导入，否则 CreateFontAsset 会因 shader 为 null 报错
        if (Shader.Find("TextMeshPro/Mobile/Distance Field") == null)
        {
            string pkg = TMPro.EditorUtilities.TMP_EditorUtility.packageFullPath +
                         "/Package Resources/TMP Essential Resources.unitypackage";
            if (File.Exists(pkg))
            {
                AssetDatabase.ImportPackage(pkg, false);
                AssetDatabase.Refresh();
                Debug.Log("[CampusSceneBuilder] 已导入 TMP Essential Resources");
            }
        }
        var font = AssetDatabase.LoadAssetAtPath<Font>("Assets/Fonts/simhei.ttf");
        if (font == null) return null;
        // 预加入界面中所有字符（中文 + 英文 + 数字 + 标点），保证图集完整
        const string chars =
            "浙大宁波理工学院·3D校园点击「开始漫游」后，视角将从西门进入校园" +
            "WASD/方向键：移动鼠标或Q/E转向Shift加速R返回西门Esc释放鼠标" +
            "图书馆选择楼层一个白格代表共继续漫游楼梯厅自动门退出直达按呼出" +
            "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz " +
            " .,:;!?()[]/-·：、，。";
        // 必须用 Dynamic 模式创建，Static 模式会拒绝 TryAddCharacters
        var asset = TMP_FontAsset.CreateFontAsset(
            font, 72, 9, GlyphRenderMode.SDFAA, 2048, 2048,
            AtlasPopulationMode.Dynamic, true);
        if (asset == null) return null;
        asset.name = "SimHeiSDF";
        bool added = asset.TryAddCharacters(chars, true);
        AssetDatabase.CreateAsset(asset, TmpFontPath);
        // atlas 贴图与材质必须作为子资产持久化，否则运行时字体材质为 null / 字形为空
        if (asset.atlasTextures != null && asset.atlasTextures.Length > 0 && asset.atlasTextures[0] != null)
            AssetDatabase.AddObjectToAsset(asset.atlasTextures[0], asset);
        if (asset.material != null)
            AssetDatabase.AddObjectToAsset(asset.material, asset);
        EditorUtility.SetDirty(asset);
        AssetDatabase.SaveAssets();
        Debug.Log("[CampusSceneBuilder] SDF字体已生成: charsOK=" + added +
            ", glyph=" + asset.glyphTable.Count + ", char=" + asset.characterTable.Count);
        return asset;
    }

    private static TextAlignmentOptions ToTmpAlign(TextAnchor a)
    {
        switch (a)
        {
            case TextAnchor.UpperLeft: return TextAlignmentOptions.TopLeft;
            case TextAnchor.UpperCenter: return TextAlignmentOptions.Top;
            case TextAnchor.UpperRight: return TextAlignmentOptions.TopRight;
            case TextAnchor.MiddleLeft: return TextAlignmentOptions.MidlineLeft;
            case TextAnchor.MiddleRight: return TextAlignmentOptions.MidlineRight;
            case TextAnchor.LowerLeft: return TextAlignmentOptions.BottomLeft;
            case TextAnchor.LowerCenter: return TextAlignmentOptions.Bottom;
            case TextAnchor.LowerRight: return TextAlignmentOptions.BottomRight;
            default: return TextAlignmentOptions.Center;
        }
    }

    private static TextMeshProUGUI MakeText(string name, Transform parent, string content, int size, Color color,
        TextAnchor align, Vector2 anchorMin, Vector2 anchorMax, TMP_FontAsset tmpFont)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var txt = go.AddComponent<TextMeshProUGUI>();
        txt.text = content;
        if (tmpFont != null) txt.font = tmpFont;
        txt.fontSize = size;
        txt.color = color;
        txt.alignment = ToTmpAlign(align);
        txt.enableAutoSizing = false;
        txt.overflowMode = TextOverflowModes.Overflow;
        txt.raycastTarget = false; // 文字不拦截按钮点击
        var r = go.GetComponent<RectTransform>();
        r.anchorMin = anchorMin;
        r.anchorMax = anchorMax;
        r.offsetMin = Vector2.zero;
        r.offsetMax = Vector2.zero;
        return txt;
    }

    private static void BuildWalkthrough(Camera overhead)
    {
        var tmpFont = EnsureTmpFont();

        // uGUI 按钮点击必需 EventSystem + StandaloneInputModule
        var esGo = new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
        esGo.GetComponent<EventSystem>().firstSelectedGameObject = null;

        // 常驻音频监听器：2D 语音播报需要场景中恰好有一个启用的 AudioListener，
        // 且与俯视/第一人称相机切换无关，避免 "There are no audio listeners" 警告
        var listenerGo = new GameObject("音频监听器");
        listenerGo.AddComponent<AudioListener>();

        // 第一人称相机（西门外起点，朝向西门全貌即 -X 方向，可穿门进入校园）
        var fpGo = new GameObject("第一人称相机");
        var fpCam = fpGo.AddComponent<Camera>();
        fpCam.clearFlags = CameraClearFlags.SolidColor;
        fpCam.backgroundColor = new Color(0.90f, 0.88f, 0.74f);
        fpCam.fieldOfView = 65f;
        fpCam.nearClipPlane = 0.1f;
        fpCam.farClipPlane = 800f;
        fpGo.transform.position = new Vector3(125f, 2.2f, 6f);
        fpGo.transform.rotation = Quaternion.Euler(0f, -90f, 0f);

        // 开始界面 Canvas
        var startCanvas = CreateCanvas("开始界面", 10);
        var mask = new GameObject("遮罩");
        mask.transform.SetParent(startCanvas.transform, false);
        var maskImg = mask.AddComponent<Image>();
        maskImg.color = new Color(0.10f, 0.12f, 0.15f, 0.55f);
        Stretch(mask.transform);

        var panel = new GameObject("标题框");
        panel.transform.SetParent(startCanvas.transform, false);
        var pImg = panel.AddComponent<Image>();
        pImg.color = new Color(0.98f, 0.97f, 0.93f, 0.98f);
        var pr = panel.GetComponent<RectTransform>();
        pr.anchorMin = pr.anchorMax = new Vector2(0.5f, 0.5f);
        pr.sizeDelta = new Vector2(680f, 400f);

        MakeText("标题", panel.transform, "浙大宁波理工学院 · 3D 校园",
            38, new Color(0.16f, 0.22f, 0.28f), TextAnchor.MiddleCenter,
            new Vector2(0f, 0.70f), new Vector2(1f, 0.94f), tmpFont);
        MakeText("说明", panel.transform,
            "点击「开始漫游」后，视角将从西门进入校园\n" +
            "WASD / 方向键：移动    鼠标 或 Q/E：转向\n" +
            "Shift：加速    R：返回西门    Esc：释放鼠标",
            22, new Color(0.28f, 0.32f, 0.38f), TextAnchor.MiddleCenter,
            new Vector2(0.05f, 0.24f), new Vector2(0.95f, 0.64f), tmpFont);

        var btnGo = new GameObject("开始按钮");
        btnGo.transform.SetParent(panel.transform, false);
        var bImg = btnGo.AddComponent<Image>();
        bImg.color = new Color(0.79f, 0.25f, 0.23f);
        var btn = btnGo.AddComponent<Button>();
        btn.transition = Selectable.Transition.ColorTint;
        var br = btnGo.GetComponent<RectTransform>();
        br.anchorMin = new Vector2(0.30f, 0.06f);
        br.anchorMax = new Vector2(0.70f, 0.20f);
        br.offsetMin = br.offsetMax = Vector2.zero;
        MakeText("按钮文字", btnGo.transform, "开始漫游", 28, Color.white, TextAnchor.MiddleCenter,
            Vector2.zero, Vector2.one, tmpFont);

        // HUD 提示条
        var hudCanvas = CreateCanvas("漫游提示", 9);
        var hudBg = new GameObject("提示底");
        hudBg.transform.SetParent(hudCanvas.transform, false);
        var hImg = hudBg.AddComponent<Image>();
        hImg.color = new Color(0f, 0f, 0f, 0.45f);
        var hr = hudBg.GetComponent<RectTransform>();
        hr.anchorMin = new Vector2(0f, 0f);
        hr.anchorMax = new Vector2(1f, 0f);
        hr.offsetMin = new Vector2(0f, 0f);
        hr.offsetMax = new Vector2(0f, 48f);
        MakeText("提示文字", hudCanvas.transform,
            "WASD/方向键 移动 · 鼠标/Q/E 转向 · Shift 加速 · R 返回西门 · Esc 释放鼠标",
            20, Color.white, TextAnchor.MiddleCenter,
            new Vector2(0f, 0f), new Vector2(1f, 0f), tmpFont);

        // 操场语音播报提示条（站上白色圆点时显示，播报结束自动隐藏）
        var guideTipPanel = new GameObject("播报提示条");
        guideTipPanel.transform.SetParent(hudCanvas.transform, false);
        var gtImg = guideTipPanel.AddComponent<Image>();
        gtImg.color = new Color(0f, 0f, 0f, 0.55f);
        var gtr = guideTipPanel.GetComponent<RectTransform>();
        gtr.anchorMin = new Vector2(0.18f, 0.84f);
        gtr.anchorMax = new Vector2(0.82f, 0.93f);
        gtr.offsetMin = gtr.offsetMax = Vector2.zero;
        var guideTip = MakeText("播报提示", guideTipPanel.transform, "",
            22, new Color(1f, 0.96f, 0.78f), TextAnchor.MiddleCenter,
            Vector2.zero, Vector2.one, tmpFont);
        guideTipPanel.SetActive(false);

        // 讲解答题面板（讲解播完后弹出，题目随机，默认隐藏）
        var quizCanvas = CreateCanvas("讲解答题", 20);
        quizCanvas.gameObject.SetActive(false);
        var quizMask = new GameObject("答题遮罩");
        quizMask.transform.SetParent(quizCanvas.transform, false);
        var qmImg = quizMask.AddComponent<Image>();
        qmImg.color = new Color(0.08f, 0.10f, 0.13f, 0.62f);
        Stretch(quizMask.transform);

        var quizCard = new GameObject("答题卡片");
        quizCard.transform.SetParent(quizCanvas.transform, false);
        var qcImg = quizCard.AddComponent<Image>();
        qcImg.color = new Color(0.98f, 0.97f, 0.93f, 0.99f);
        var qcr = quizCard.GetComponent<RectTransform>();
        qcr.anchorMin = qcr.anchorMax = new Vector2(0.5f, 0.5f);
        qcr.sizeDelta = new Vector2(760f, 560f);

        var quizTitle = MakeText("答题标题", quizCard.transform, "讲解小问答",
            30, new Color(0.16f, 0.22f, 0.28f), TextAnchor.MiddleCenter,
            new Vector2(0f, 0.88f), new Vector2(0.90f, 0.98f), tmpFont);
        var quizQuestion = MakeText("答题题干", quizCard.transform, "",
            24, new Color(0.18f, 0.22f, 0.28f), TextAnchor.MiddleCenter,
            new Vector2(0.05f, 0.60f), new Vector2(0.95f, 0.86f), tmpFont);

        var quizOptionBtns = new Button[4];
        var quizOptionTexts = new TMPro.TextMeshProUGUI[4];
        for (int i = 0; i < 4; i++)
        {
            var optGo = new GameObject("选项" + (i + 1));
            optGo.transform.SetParent(quizCard.transform, false);
            var oi = optGo.AddComponent<Image>();
            oi.color = new Color(0.94f, 0.95f, 0.97f, 1f);
            var ob = optGo.AddComponent<Button>();
            ob.transition = Selectable.Transition.None;
            var or = optGo.GetComponent<RectTransform>();
            float top = 0.60f - i * 0.095f;
            or.anchorMin = new Vector2(0.07f, top - 0.08f);
            or.anchorMax = new Vector2(0.93f, top);
            or.offsetMin = or.offsetMax = Vector2.zero;
            quizOptionTexts[i] = MakeText("选项文字", optGo.transform, "",
                22, new Color(0.20f, 0.24f, 0.30f), TextAnchor.MiddleLeft,
                new Vector2(0.02f, 0f), new Vector2(0.98f, 1f), tmpFont);
            quizOptionBtns[i] = ob;
        }
        var quizFeedback = MakeText("答题反馈", quizCard.transform, "",
            20, new Color(0.72f, 0.24f, 0.22f), TextAnchor.MiddleCenter,
            new Vector2(0.05f, 0.13f), new Vector2(0.95f, 0.20f), tmpFont);

        var quizNextGo = new GameObject("下一题按钮");
        quizNextGo.transform.SetParent(quizCard.transform, false);
        var qnImg = quizNextGo.AddComponent<Image>();
        qnImg.color = new Color(0.79f, 0.25f, 0.23f);
        var quizNextBtn = quizNextGo.AddComponent<Button>();
        var qnr = quizNextGo.GetComponent<RectTransform>();
        qnr.anchorMin = new Vector2(0.30f, 0.035f);
        qnr.anchorMax = new Vector2(0.70f, 0.115f);
        qnr.offsetMin = qnr.offsetMax = Vector2.zero;
        var quizNextText = MakeText("下一题文字", quizNextGo.transform, "下一题",
            24, Color.white, TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, tmpFont);

        var quizCloseGo = new GameObject("关闭答题按钮");
        quizCloseGo.transform.SetParent(quizCard.transform, false);
        var qcImg2 = quizCloseGo.AddComponent<Image>();
        qcImg2.color = new Color(0.60f, 0.64f, 0.68f);
        var quizCloseBtn = quizCloseGo.AddComponent<Button>();
        var qcbr = quizCloseGo.GetComponent<RectTransform>();
        qcbr.anchorMin = new Vector2(0.90f, 0.89f);
        qcbr.anchorMax = new Vector2(0.98f, 0.97f);
        qcbr.offsetMin = qcbr.offsetMax = Vector2.zero;
        MakeText("关闭答题文字", quizCloseGo.transform, "×", 26, Color.white,
            TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, tmpFont);
        quizNextBtn.gameObject.SetActive(false);

        // 漫游控制器
        var ctrlGo = new GameObject("校园漫游控制器");
        var ctrl = ctrlGo.AddComponent<CampusWalkthrough>();
        ctrl.overheadCamera = overhead;
        ctrl.fpCamera = fpCam;
        ctrl.startCanvas = startCanvas;
        ctrl.hudCanvas = hudCanvas;
        ctrl.startButton = btn;
        ctrl.startPosition = new Vector3(125f, 2.2f, 6f);
        ctrl.startEuler = new Vector3(0f, -90f, 0f);
        ctrl.buildingColliders = BuildingColliders.ToArray();
        // 碰撞盒高度区间（区分一楼校史馆 0.9 与 2F+ 楼梯厅，缺省全高度）
        int nc = ctrl.buildingColliders.Length;
        var cMin = new float[nc]; var cMax = new float[nc];
        for (int i = 0; i < nc; i++)
        {
            if (ColliderHeightRanges.TryGetValue(i, out var rg)) { cMin[i] = rg.x; cMax[i] = rg.y; }
            else { cMin[i] = -100f; cMax[i] = 100f; }
        }
        ctrl.colliderMinY = cMin;
        ctrl.colliderMaxY = cMax;
        // 河流折线（世界坐标 = 逻辑 X 取反），仅两座桥可通行
        var worldRiver = new Vector2[RiverPath.Length];
        for (int i = 0; i < RiverPath.Length; i++)
            worldRiver[i] = new Vector2(-RiverPath[i].x, RiverPath[i].y);
        ctrl.riverPath = worldRiver;
        ctrl.riverHalfWidth = RiverWidth * 0.5f;
        ctrl.bridgeRects = BridgeRects.ToArray(); // 由各座桥统一登记（含扶手内侧对齐的可通行区）
        ctrl.stairZones = StairZones.ToArray();   // 图书馆东西两侧台阶区（可走且不穿模）
        ctrl.annexStairZone = AnnexStairZone;     // 校史馆3阶小台阶
        ctrl.hallFloorZone = HallFloorZone;       // 校史馆一楼展厅地面区
        ctrl.hallFloorHeight = HallFloorHeight;
        ctrl.gymBleacherZone = GymBleacherZone;   // 体育馆北侧看台（可逐级走上）
        ctrl.gymBleacherRise = GymBleacherRise;
        ctrl.gymBleacherRows = GymBleacherRows;
        ctrl.libraryHallZone = LibraryHallZone;   // 图书馆内部区域
        ctrl.libraryFloorBaseY = LibraryFloorBaseY;
        ctrl.libraryFloorStep = LibraryFloorStep;
        ctrl.libraryCurrentFloorY = LibraryFloorBaseY;
        ctrl.stairwellZone = StairwellZone;       // 西北角折返楼梯间（世界坐标范围）
        ctrl.stairwellBaseY = StairwellBaseY;
        ctrl.stairwellFloorH = StairwellFloorH;
        ctrl.stairwellFloors = StairwellFloors;
        ctrl.stairwellRunZ0 = StairwellRunZ0;
        ctrl.stairwellRunZ1 = StairwellRunZ1;
        ctrl.stairwellDivLogicalX = StairwellDivLogicalX;
        // 操场语音导览：白色圆点世界坐标 = 逻辑 (14,-14) 取反 X = (-14,-14)
        ctrl.fieldGuideCenter = new Vector3(-14f, 0f, -14f);
        ctrl.fieldGuideRadius = 1.6f;
        ctrl.fieldGuideClipName = "field_guide";
        // 校史馆语音导览：进门后白色圆点世界坐标 = 逻辑 (12.5,4.5) 取反 X = (-12.5,4.5)
        ctrl.hallGuideCenter = new Vector3(-12.5f, 0f, 4.5f);
        ctrl.hallGuideRadius = 1.4f;
        ctrl.hallGuideClipName = "hall_guide";
        // 体育馆语音导览：南门洞内走廊白色圆点世界坐标 = 逻辑 (34,-52.6) 取反 X = (-34,-52.6)
        ctrl.gymGuideCenter = new Vector3(-34f, 0f, -52.6f);
        ctrl.gymGuideRadius = 1.4f;
        ctrl.gymGuideClipName = "gym_guide";
        // 图书馆各层语音导览：每层楼梯间门内白色圆点（世界坐标含地面高度 Y），对应门牌 2F~9F
        ctrl.libraryFloorGuideCenters = LibraryFloorGuideCenters.ToArray();
        ctrl.libraryFloorGuideRadius = 1.4f;
        ctrl.libraryFloorGuideClipNames = new string[LibraryFloorGuideCenters.Count];
        ctrl.libraryFloorGuideTips = new string[LibraryFloorGuideCenters.Count];
        for (int f = 0; f < LibraryFloorGuideCenters.Count; f++)
        {
            int floorNo = f + 2;
            ctrl.libraryFloorGuideClipNames[f] = "lib_floor_" + floorNo + "f";
            ctrl.libraryFloorGuideTips[f] = "正在播报：浙大宁波理工学院 · 图书馆 " + floorNo + "F";
        }
        ctrl.guideTipText = guideTip;
        ctrl.guideTipPanel = guideTipPanel;
        ctrl.quizCanvas = quizCanvas;
        ctrl.quizTitleText = quizTitle;
        ctrl.quizQuestionText = quizQuestion;
        ctrl.quizFeedbackText = quizFeedback;
        ctrl.quizOptionButtons = quizOptionBtns;
        ctrl.quizOptionTexts = quizOptionTexts;
        ctrl.quizNextButton = quizNextBtn;
        ctrl.quizNextText = quizNextText;
        ctrl.quizCloseButton = quizCloseBtn;
        // 装配全部自动门（校史馆门 + 图书馆东西门）：靠近自动推开，未开够时动态阻挡
        var doors = new List<HallAutoDoor>();
        if (AutoDoorPivotNegX != null && AutoDoorPivotPosX != null)
        {
            var doorGo = new GameObject("校史馆_自动门控制器");
            doorGo.transform.SetParent(_root, false);
            var door = doorGo.AddComponent<HallAutoDoor>();
            door.playerCamera = fpCam.transform;
            door.leftPivot = AutoDoorPivotNegX;    // 门扇朝 -X
            door.rightPivot = AutoDoorPivotPosX;   // 门扇朝 +X
            door.doorCenter = AutoDoorCenter;
            door.doorBarrier = AutoDoorBarrier;
            doors.Add(door);
        }
        foreach (var spec in LibAutoDoors)
        {
            if (spec.LeftPivot == null || spec.RightPivot == null) continue;
            var doorGo = new GameObject(spec.Name + "_控制器");
            doorGo.transform.SetParent(_root, false);
            var door = doorGo.AddComponent<HallAutoDoor>();
            door.playerCamera = fpCam.transform;
            door.leftPivot = spec.LeftPivot;
            door.rightPivot = spec.RightPivot;
            door.leftBaseYaw = spec.BaseYaw;
            door.rightBaseYaw = spec.BaseYaw;
            door.leftOpenSign = spec.LeftSign;
            door.rightOpenSign = spec.RightSign;
            door.doorCenter = spec.Center;
            door.doorBarrier = spec.Barrier;
            door.barrierMinY = LibraryFloorBaseY - 1.4f;
            door.triggerDistance = 5.5f;
            doors.Add(door);
        }
        ctrl.autoDoors = doors.ToArray();

        // 无选层 UI：改由角落折返楼梯逐级步行上楼

        Debug.Log("[CampusSceneBuilder] 桥面通行区=" + ctrl.bridgeRects.Length + " 处, 台阶区=" + ctrl.stairZones.Length + " 处, 校史馆小台阶=" + (AnnexStairZone.z > 0f ? "已登记" : "未登记") + ", 一楼展厅=" + (HallFloorZone.z > 0f ? "已登记" : "未登记") + ", 自动门=" + doors.Count + " 扇, 碰撞高度区间=" + ColliderHeightRanges.Count + " 处");
        // 持久化绑定按钮点击（进入 Play 直接生效，不依赖运行时 AddListener 顺序）
        UnityEditor.Events.UnityEventTools.AddPersistentListener(btn.onClick, ctrl.StartWalkthrough);
        Debug.Log("[CampusSceneBuilder] 漫游系统已创建, SDF字体=" + (tmpFont != null ? tmpFont.name : "NULL") +
            ", 碰撞盒=" + ctrl.buildingColliders.Length);
    }

    private static void RenderPreview()
    {
        var cam = Camera.main;
        if (cam == null)
        {
            var cams = UnityEngine.Object.FindObjectsOfType<Camera>();
            if (cams.Length == 0) return;
            cam = cams[0];
        }
        int w = 1400, h = 1000;
        var rt = new RenderTexture(w, h, 24);
        var prev = cam.targetTexture;
        cam.targetTexture = rt;
        cam.Render();
        cam.targetTexture = prev;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        File.WriteAllBytes(PreviewPath, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        Debug.Log("[CampusSceneBuilder] 预览图已输出: " + PreviewPath);

        // 额外渲染「西门出发视角」（第一人称相机在出生点，正对西门全貌）
        Camera fp = null;
        foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>())
            if (c.gameObject.name == "第一人称相机") { fp = c; break; }
        if (fp != null)
        {
            int fw = 1280, fh = 720;
            var frt = new RenderTexture(fw, fh, 24);
            var fprev = fp.targetTexture;
            fp.targetTexture = frt;
            fp.Render();
            fp.targetTexture = fprev;
            RenderTexture.active = frt;
            var ftex = new Texture2D(fw, fh, TextureFormat.RGB24, false);
            ftex.ReadPixels(new Rect(0, 0, fw, fh), 0, 0);
            ftex.Apply();
            RenderTexture.active = null;
            string fpPath = @"C:\Users\15205\WorkBuddy\2026-12-22-14-01-31\westgate_view.png";
            File.WriteAllBytes(fpPath, ftex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(ftex);
            frt.Release();
            UnityEngine.Object.DestroyImmediate(frt);
            Debug.Log("[CampusSceneBuilder] 西门视角图已输出: " + fpPath);
        }

        // 西门门楼与西围墙衔接、门前白色护栏特写（核对无缺口、护栏不穿模）
        RenderCloseUp("westgate_fence_check.png", new Vector3(128f, 42f, 6f), new Vector3(103f, 2f, 6f), 62f);
        // 河流西北入口门洞式围墙特写（核对门洞两侧墙墩与西围墙实墙端严丝合缝、无断口）
        RenderCloseUp("west_river_fence_check.png", new Vector3(82f, 26f, -48f), new Vector3(103f, 2f, -48f), 62f);
        // 蓝色指示牌近景特写（核对立柱、箭头指向与双面白字）
        RenderCloseUp("blue_sign_check.png", new Vector3(96f, 5.2f, 17f), new Vector3(96f, 2.3f, 11f), 55f);
        // 校史馆门前俯视特写（核对门前绿地/圆形物体是否与台阶、人行道重叠，树是否压球场）
        RenderCloseUp("hall_front_top.png", new Vector3(-12.5f, 46f, -6f), new Vector3(-12.5f, 0f, -8f), 62f);
        // 额外渲染「操场—体育馆新桥」局部特写（核对桥面与扶手）
        RenderCloseUp("bridge_check.png", new Vector3(5f, 62f, 10f), new Vector3(-30f, 0f, -37.5f));
        // 图书馆特写（从东门方向斜看，核对东向大台阶、竖条窗与屋顶采光天窗）
        RenderCloseUp("library_check.png", new Vector3(-44f, 44f, 52f), new Vector3(4f, 20f, 14f));
        // 校史馆小门特写（从北侧看东北方一楼小门、金色牌匾与 3 阶小台阶）
        RenderCloseUp("museum_check.png", new Vector3(-12.5f, 8.5f, -14f), new Vector3(-12.5f, 2.4f, 0.6f));
        // 校史馆一楼展厅内部特写（从校史馆门内看向南主题墙与东西时间轴展板）
        RenderCloseUp("hall_check.png", new Vector3(-12.5f, 3.1f, 4f), new Vector3(-6f, 2.6f, 25f));
        // 新宿舍北方网球场围栏特写（从东南上方俯视，核对铁艺围栏与南北入口）
        RenderCloseUp("court_check.png", new Vector3(30f, 62f, 22f), new Vector3(-10f, 0f, 46f));
        // 校史馆自动门「推开状态」特写：从当前场景查找铰链，临时旋到开启角，渲染后复原（核对开门朝室内、不穿模）
        var pNeg = GameObject.Find("校史馆_左门扇_铰链");
        var pPos = GameObject.Find("校史馆_右门扇_铰链");
        if (pNeg != null && pPos != null)
        {
            pNeg.transform.localRotation = Quaternion.Euler(0f, 88f, 0f);
            pPos.transform.localRotation = Quaternion.Euler(0f, -88f, 0f);
            RenderCloseUp("door_open_check.png", new Vector3(-5f, 4.2f, -5f), new Vector3(-12.5f, 2.3f, 3f));
            pNeg.transform.localRotation = Quaternion.identity;
            pPos.transform.localRotation = Quaternion.identity;
        }
        // 图书馆东门自动门特写（大台阶顶端、原蓝色玻璃改为金色门框自动门）
        RenderCloseUp("lib_gate_check.png", new Vector3(-29f, 11f, 5f), new Vector3(-17f, 6.2f, 14f));
        // 图书馆东门门楣与门扇顶接缝正对特写（核对门顶严丝合缝、无穿模缝）
        RenderCloseUp("lib_gate_top.png", new Vector3(-24f, 8.4f, 14f), new Vector3(-17.09f, 7.85f, 14f), 52f);
        // 校园人行道深炭灰石板核对（俯视宿舍区人行道与广场）
        RenderCloseUp("footpath_check.png", new Vector3(-60f, 34f, 55f), new Vector3(-60f, 0f, 42f), 70f);
        // 图书馆前整片空地与四周环绕人行道核对（俯视）
        RenderCloseUp("lib_plaza_check.png", new Vector3(-6f, 82f, 62f), new Vector3(-6f, 0f, 14f), 62f);
        // 东门偏北第一座桥（中桥）下桥人行道与后移的三期宿舍核对（俯视）
        RenderCloseUp("bridge_path_check.png", new Vector3(-82f, 62f, 24f), new Vector3(-82f, 0f, -16f), 62f);
        // 北门红墙建筑（四期宿舍）后移与楼前人行道核对（俯视）
        RenderCloseUp("north_red_path_check.png", new Vector3(10f, 62f, -20f), new Vector3(10f, 0f, -62f), 62f);
        // 图书馆北门（校史馆门）通道与台阶衔接核对（低角度，世界X=-12.5 对应逻辑 X=12.5）
        RenderCloseUp("lib_north_gate_check.png", new Vector3(-12.5f, 7f, -13f), new Vector3(-12.5f, 0.5f, 1f), 66f);
        // 图书馆西北角折返楼梯间内部（沿西跑轴线由南向北仰视，逐级踏步与翻倍后的北拐角折返平台一览，避开分隔矮墙）
        RenderCloseUp("lib_stairwell.png", new Vector3(2.85f, 5.55f, 8.1f), new Vector3(2.85f, 8.2f, 2.4f), 70f);
        // 楼梯拐角核对（从北折返平台朝南俯视，检查红墙与踏步之间的缝隙/空洞）
        RenderCloseUp("lib_corner_check.png", new Vector3(1.6f, 9.6f, 2.2f), new Vector3(1.6f, 7.6f, 8.6f), 78f);
        // 复现用户视角：沿西跑南端朝北看主体红砖西墙与西跑踏步接缝（世界X=+4.3为红墙，+3.0为西跑）
        RenderCloseUp("lib_corner_west.png", new Vector3(3.0f, 8.0f, 8.3f), new Vector3(3.75f, 9.2f, 2.4f), 72f);
        // 图书馆楼梯间 2F 门与楼层号门牌特写（门牌朝南 +Z，核对清晰不镜像、不穿楼板）
        RenderCloseUp("lib_door_check.png", new Vector3(1.6f, 8.2f, 14.5f), new Vector3(1.6f, 8.0f, 9.0f), 55f);
        // 图书馆 2F 阅览桌椅特写（核对桌面/凳子与白色地板天花板）
        RenderCloseUp("lib_desks_check.png", new Vector3(-6f, 13.7f, 23f), new Vector3(-6f, 11.2f, 13f), 70f);
        // 图书馆剖视核对（临时隐藏各层楼板，一次看清全部折返楼梯与 2F~9F 门牌，渲染后恢复）
        var slabs = new List<GameObject>();
        foreach (var go in UnityEngine.Object.FindObjectsOfType<GameObject>())
            if (go.name.StartsWith("图书馆_地板") || go.name.StartsWith("图书馆_天花") || go.name.StartsWith("图书馆_南平台")) { slabs.Add(go); go.SetActive(false); }
        RenderCloseUp("lib_floors_check.png", new Vector3(1.6f, 26f, 25.5f), new Vector3(1.6f, 24f, 5f), 108f);
        foreach (var go in slabs) go.SetActive(true);

        // 操场重建核对：标准红色5条跑道 + 长方形草地足球场（俯视 + 北侧斜视）
        RenderCloseUp("field_rebuild_top.png",  new Vector3(-14f, 60f, -13.8f), new Vector3(-14f, 0f, -14f), 62f);
        RenderCloseUp("field_rebuild_view.png", new Vector3(-14f, 16f, -42f),   new Vector3(-14f, 0f, -14f), 62f);

        // 图书馆门口笔直横道旁绿色草地核对（俯视 + 沿横道第一人称）
        RenderCloseUp("straight_top.png",  new Vector3(55f, 62f, 14f), new Vector3(55f, 0f, 14.01f), 62f);
        RenderCloseUp("straight_view.png", new Vector3(74f, 2.0f, 14f), new Vector3(20f, 2.0f, 14f), 62f);

        // 操场语音导览白色圆点核对（俯视全景 + 第一人称近景，圆点世界坐标 -14,-14）
        RenderCloseUp("audio_dot_top.png",  new Vector3(-14f, 26f, -13.8f), new Vector3(-14f, 0f, -14f), 62f);
        RenderCloseUp("audio_dot_near.png", new Vector3(-14f, 2.2f, -8f),   new Vector3(-14f, 0.2f, -14f), 62f);

        // 体育馆圆环形外观核对（东南上方斜视，逻辑中心 34,-68 → 世界 -34,-68，R=19 拉远）
        RenderCloseUp("gym_exterior.png", new Vector3(8f, 44f, -34f), new Vector3(-34f, 8f, -68f), 60f);
        // 体育馆馆内视角核对（不隐藏穹顶，站在中央球场抬头看封闭顶与内圆墙门洞，确认顶部封闭）
        RenderCloseUp("gym_inside_closed.png", new Vector3(-34f, 2.0f, -57f), new Vector3(-34f, 14f, -74f), 80f);
        // 体育馆内部俯视核对（临时隐藏穹顶/檐口/桁架/横框/悬挂旗，一次看清外圆→乒乓桌环带→圆形走廊→内圆门洞→中央球场）
        var gymRoof = new List<GameObject>();
        foreach (var go in UnityEngine.Object.FindObjectsOfType<GameObject>())
            if (go.name.StartsWith("体育馆_穹顶") || go.name.StartsWith("体育馆_檐口") ||
                go.name.StartsWith("体育馆_桁架") || go.name.StartsWith("体育馆_幕墙横框") ||
                go.name.StartsWith("体育馆_悬挂旗")) { gymRoof.Add(go); go.SetActive(false); }
        RenderCloseUp("gym_interior.png", new Vector3(-34f, 70f, -68f), new Vector3(-34f, 0f, -68f), 66f);
        // 体育馆入口语音导览白色圆点核对（南门洞内走廊 r=15.4，世界 -34,-52.6）
        RenderCloseUp("gym_dot_check.png", new Vector3(-34f, 22f, -50f), new Vector3(-34f, 0f, -52.6f), 60f);
        foreach (var go in gymRoof) go.SetActive(true);
        // 体育馆出来向东人行道与前方连接核对（俯视：河两侧沿河_北岸东端接三期宿舍西侧、沿河_内侧北岸东端接中桥西接人行道）
        RenderCloseUp("gym_east_path_check.png", new Vector3(-74f, 62f, -20f), new Vector3(-74f, 0f, -20f), 62f);
        // 中桥两岸四条沿河路汇合补接核对（沿河_内侧东岸起点、沿河_东岸起点均接到中桥人行道）
        RenderCloseUp("bridge_join_check.png", new Vector3(-74f, 45f, -10f), new Vector3(-74f, 0f, -10f), 55f);
        // 东北方通向蓝房子(云创)的人行道接通北门核对（俯视：逻辑 74,-70 → 世界 -74,-70）
        RenderCloseUp("ne_blue_gate_check.png", new Vector3(-74f, 78f, -70f), new Vector3(-74f, 0f, -70f), 58f);
    }

    private static void RenderCloseUp(string fileName, Vector3 camPos, Vector3 lookAt, float fov = 50f)
    {
        var go = new GameObject("特写相机_临时");
        var c = go.AddComponent<Camera>();
        c.clearFlags = CameraClearFlags.SolidColor;
        c.backgroundColor = new Color(0.90f, 0.88f, 0.74f);
        c.fieldOfView = fov;
        c.nearClipPlane = 0.5f;
        c.farClipPlane = 400f;
        go.transform.position = camPos;
        go.transform.LookAt(lookAt);
        int w = 1000, h = 700;
        var rt = new RenderTexture(w, h, 24);
        c.targetTexture = rt;
        c.Render();
        c.targetTexture = null;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        string path = @"C:\Users\15205\WorkBuddy\2026-12-22-14-01-31\" + fileName;
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        rt.Release();
        UnityEngine.Object.DestroyImmediate(rt);
        UnityEngine.Object.DestroyImmediate(go);
        Debug.Log("[CampusSceneBuilder] 特写图已输出: " + path);
    }
}
