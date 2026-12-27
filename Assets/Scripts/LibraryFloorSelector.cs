using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 图书馆选层（无楼梯）：进门即弹出 7 个白格楼层按钮（一格一层，共 7 层）与「退出图书馆」按钮。
/// 点选楼层后直接抵达对应楼层并恢复漫游；点「退出图书馆」直接送出门外。
/// 在馆内按 F 可随时重新呼出面板，Esc 收起面板在当前层继续漫游。
/// </summary>
public class LibraryFloorSelector : MonoBehaviour
{
    [Header("漫游控制器与玩家相机")]
    public CampusWalkthrough walkthrough;
    public Transform playerCamera;

    [Header("选层面板")]
    public GameObject floorPanel;
    public Transform buttonsRoot; // 7 个白格按钮（从 1F 到 7F）

    [Header("楼层塔世界坐标（X, Z）")]
    public Vector2 towerWorld;

    private const float EyeHeight = 2.2f;
    private bool _panelOpen;
    private bool _dismissed;
    private int _currentFloor = 1;
    private float _entrySide = 1f; // 最近一次在馆外时相对塔的方向：+1 西门外(世界+X)，-1 东门外(世界-X)

    void Start()
    {
        if (buttonsRoot != null)
        {
            for (int i = 0; i < buttonsRoot.childCount; i++)
            {
                int floor = i + 1;
                var btn = buttonsRoot.GetChild(i).GetComponent<Button>();
                if (btn != null) btn.onClick.AddListener(() => SelectFloor(floor));
            }
        }
        if (floorPanel != null) floorPanel.SetActive(false);
    }

    void Update()
    {
        if (walkthrough == null || !walkthrough.Started || playerCamera == null || floorPanel == null) return;

        var p = playerCamera.position;
        float footY = p.y - EyeHeight;
        bool inHall = walkthrough.InLibraryHall(p.x, p.z) &&
                      footY >= walkthrough.libraryFloorBaseY - 1.4f;

        if (!inHall)
        {
            // 记录进馆侧，供「退出图书馆」从同一侧出门
            _entrySide = p.x >= towerWorld.x ? 1f : -1f;
            _dismissed = false; // 离开图书馆后复位，下次进门可再次选层
            if (_panelOpen) ClosePanel();
            return;
        }
        // 馆内按 F 随时重新呼出面板（换层或退出）
        if (Input.GetKeyDown(KeyCode.F) && !_panelOpen) OpenPanel();
        if (!_panelOpen && !_dismissed) OpenPanel();
        if (_panelOpen && Input.GetKeyDown(KeyCode.Escape)) DismissPanel();
    }

    void OpenPanel()
    {
        _panelOpen = true;
        floorPanel.SetActive(true);
        if (walkthrough != null) walkthrough.uiMode = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        UpdateHighlight();
    }

    void ClosePanel()
    {
        _panelOpen = false;
        floorPanel.SetActive(false);
        if (walkthrough != null) walkthrough.uiMode = false;
    }

    /// <summary>按 Esc 收起面板，在当前层继续漫游</summary>
    public void DismissPanel()
    {
        _dismissed = true;
        ClosePanel();
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    /// <summary>点选楼层：直接抵达对应楼层回廊并恢复漫游（无楼梯、无过渡动画）</summary>
    public void SelectFloor(int floor)
    {
        floor = Mathf.Clamp(floor, 1, 7);
        _currentFloor = floor;
        if (walkthrough != null) walkthrough.librarySelectedFloor = floor;
        float targetY = walkthrough.libraryFloorBaseY + (floor - 1) * walkthrough.libraryFloorStep;
        // 落点选在楼层塔同侧回廊楼板上（距塔 6.2m，避开中庭挑空与塔身）
        float side = playerCamera.position.x >= towerWorld.x ? 1f : -1f;
        Vector3 to = new Vector3(towerWorld.x + side * 6.2f, targetY + EyeHeight, towerWorld.y);
        playerCamera.position = to;
        if (walkthrough != null) walkthrough.libraryCurrentFloorY = targetY;
        UpdateHighlight();
        DismissPanel(); // 选完直接恢复漫游，可在该层走动
    }

    /// <summary>点「退出图书馆」：直接送回进门一侧的门外地面并恢复漫游</summary>
    public void ExitLibrary()
    {
        float exitX = towerWorld.x + _entrySide * (walkthrough.libraryHallZone.z + 9.5f);
        playerCamera.position = new Vector3(exitX, EyeHeight, towerWorld.y);
        if (walkthrough != null) walkthrough.libraryCurrentFloorY = walkthrough.libraryFloorBaseY;
        _dismissed = true;
        ClosePanel();
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    void UpdateHighlight()
    {
        if (buttonsRoot == null) return;
        for (int i = 0; i < buttonsRoot.childCount; i++)
        {
            var img = buttonsRoot.GetChild(i).GetComponent<Image>();
            if (img == null) continue;
            img.color = (i + 1 == _currentFloor)
                ? new Color(0.95f, 0.80f, 0.36f, 1f)
                : new Color(0.98f, 0.98f, 0.96f, 1f);
        }
    }
}
