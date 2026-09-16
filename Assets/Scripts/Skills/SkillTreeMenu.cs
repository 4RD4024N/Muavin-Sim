using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// T toggles a prerequisite-and-cost-gated skill tree, built at runtime from SkillTreeData
// so nodes can be added/repositioned by editing the data asset alone. Unlock/point state
// persists via PlayerPrefs the same way SettingsMenu persists sensitivity/volume - same
// toggle/cursor pattern as SettingsMenu (P), just on a different key so the two don't
// collide. There's no XP/leveling system yet, so "Add Skill Point" is the only source of
// points for now; Reset refunds every unlocked node's cost and clears the tree.
public class SkillTreeMenu : MonoBehaviour
{
    private const string UnlockedPrefKey = "Skills.Unlocked";
    private const string PointsPrefKey = "Skills.Points";

    private static readonly Color UnlockedColor = new Color(0.25f, 0.65f, 0.35f, 1f);
    private static readonly Color EligibleColor = new Color(0.25f, 0.4f, 0.7f, 1f);
    private static readonly Color UnaffordableColor = new Color(0.6f, 0.45f, 0.15f, 1f);
    private static readonly Color LockedColor = new Color(0.2f, 0.2f, 0.22f, 1f);
    private static readonly Color ConnectorColor = new Color(1f, 1f, 1f, 0.25f);

    [SerializeField] private GameObject panelRoot;
    [SerializeField] private RectTransform treeArea;
    [SerializeField] private SkillTreeData treeData;
    [SerializeField] private Text pointsText;
    [SerializeField] private Button addPointButton;
    [SerializeField] private Button resetButton;
    [SerializeField] private Button closeButton;

    private readonly HashSet<string> unlockedIds = new HashSet<string>();
    private readonly Dictionary<string, Button> nodeButtons = new Dictionary<string, Button>();
    private readonly Dictionary<string, Image> nodeBackgrounds = new Dictionary<string, Image>();
    private int skillPoints;

    private void Awake()
    {
        panelRoot.SetActive(false);

        LoadState();
        BuildTree();
        UpdatePointsLabel();

        if (addPointButton != null)
            addPointButton.onClick.AddListener(OnAddSkillPoint);
        if (resetButton != null)
            resetButton.onClick.AddListener(OnResetTree);
        if (closeButton != null)
            closeButton.onClick.AddListener(CloseMenu);
    }

    private void Update()
    {
        if (Keyboard.current != null && Keyboard.current.tKey.wasPressedThisFrame)
            ToggleMenu();
    }

    private void ToggleMenu()
    {
        bool opening = !panelRoot.activeSelf;
        panelRoot.SetActive(opening);

        Cursor.lockState = opening ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = opening;
    }

    private void CloseMenu()
    {
        panelRoot.SetActive(false);
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private void BuildTree()
    {
        if (treeArea == null || treeData == null || treeData.nodes == null)
            return;

        // Connectors are created first so sibling order draws them behind the node
        // buttons added afterward.
        foreach (SkillNodeDefinition node in treeData.nodes)
        {
            if (node.prerequisiteIds == null)
                continue;

            foreach (string prerequisiteId in node.prerequisiteIds)
            {
                SkillNodeDefinition prerequisite = FindNode(prerequisiteId);
                if (prerequisite != null)
                    CreateConnector(prerequisite.position, node.position);
            }
        }

        foreach (SkillNodeDefinition node in treeData.nodes)
            CreateNodeButton(node);

        RefreshAllNodeVisuals();
    }

    private void CreateConnector(Vector2 from, Vector2 to)
    {
        GameObject lineObj = new GameObject("Connector", typeof(RectTransform), typeof(Image));
        lineObj.transform.SetParent(treeArea, false);

        Vector2 diff = to - from;
        float length = diff.magnitude;
        float angle = Mathf.Atan2(diff.y, diff.x) * Mathf.Rad2Deg;

        RectTransform rect = lineObj.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(length, 4f);
        rect.anchoredPosition = from + diff * 0.5f;
        rect.localRotation = Quaternion.Euler(0f, 0f, angle);

        lineObj.GetComponent<Image>().color = ConnectorColor;
    }

    private void CreateNodeButton(SkillNodeDefinition node)
    {
        GameObject nodeObj = new GameObject($"Node_{node.id}", typeof(RectTransform), typeof(Image));
        nodeObj.transform.SetParent(treeArea, false);

        RectTransform rect = nodeObj.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(140f, 64f);
        rect.anchoredPosition = node.position;

        Image background = nodeObj.GetComponent<Image>();

        Button button = nodeObj.AddComponent<Button>();
        button.targetGraphic = background;

        GameObject textObj = new GameObject("Text", typeof(RectTransform));
        textObj.transform.SetParent(nodeObj.transform, false);
        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(6f, 4f);
        textRect.offsetMax = new Vector2(-6f, -4f);

        Text text = textObj.AddComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = 13;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.text = $"{node.displayName}\n({FormatCost(node.cost)})";

        string id = node.id;
        button.onClick.AddListener(() => OnNodeClicked(id));

        nodeButtons[id] = button;
        nodeBackgrounds[id] = background;
    }

    private static string FormatCost(int cost)
        => cost <= 0 ? "Free" : $"{cost} pt{(cost == 1 ? string.Empty : "s")}";

    private void OnNodeClicked(string id)
    {
        SkillNodeDefinition node = FindNode(id);
        if (node == null || unlockedIds.Contains(id) || !ArePrerequisitesMet(node) || skillPoints < node.cost)
            return;

        skillPoints -= node.cost;
        unlockedIds.Add(id);
        SaveState();
        RefreshAllNodeVisuals();
        UpdatePointsLabel();
    }

    private void OnAddSkillPoint()
    {
        skillPoints++;
        SaveState();
        RefreshAllNodeVisuals();
        UpdatePointsLabel();
    }

    // Refunds every unlocked node's cost back into the pool and clears the tree, so the
    // player can freely redistribute points into a different build.
    private void OnResetTree()
    {
        foreach (string id in unlockedIds)
        {
            SkillNodeDefinition node = FindNode(id);
            if (node != null)
                skillPoints += node.cost;
        }

        unlockedIds.Clear();
        SaveState();
        RefreshAllNodeVisuals();
        UpdatePointsLabel();
    }

    private void RefreshAllNodeVisuals()
    {
        foreach (SkillNodeDefinition node in treeData.nodes)
            RefreshNodeVisual(node);
    }

    private void RefreshNodeVisual(SkillNodeDefinition node)
    {
        bool unlocked = unlockedIds.Contains(node.id);
        bool prerequisitesMet = ArePrerequisitesMet(node);
        bool affordable = skillPoints >= node.cost;
        bool eligible = !unlocked && prerequisitesMet && affordable;

        Color color;
        if (unlocked) color = UnlockedColor;
        else if (!prerequisitesMet) color = LockedColor;
        else if (!affordable) color = UnaffordableColor;
        else color = EligibleColor;

        if (nodeBackgrounds.TryGetValue(node.id, out Image background))
            background.color = color;

        if (nodeButtons.TryGetValue(node.id, out Button button))
            button.interactable = eligible;
    }

    private bool ArePrerequisitesMet(SkillNodeDefinition node)
    {
        if (node.prerequisiteIds == null)
            return true;

        foreach (string prerequisiteId in node.prerequisiteIds)
            if (!unlockedIds.Contains(prerequisiteId)) return false;

        return true;
    }

    private SkillNodeDefinition FindNode(string id)
    {
        foreach (SkillNodeDefinition node in treeData.nodes)
            if (node.id == id) return node;

        return null;
    }

    private void UpdatePointsLabel()
    {
        if (pointsText != null)
            pointsText.text = $"Skill Points: {skillPoints}";
    }

    private void LoadState()
    {
        unlockedIds.Clear();
        string saved = PlayerPrefs.GetString(UnlockedPrefKey, string.Empty);
        if (!string.IsNullOrEmpty(saved))
        {
            foreach (string id in saved.Split(','))
                if (!string.IsNullOrEmpty(id)) unlockedIds.Add(id);
        }

        skillPoints = PlayerPrefs.GetInt(PointsPrefKey, 0);
    }

    private void SaveState()
    {
        PlayerPrefs.SetString(UnlockedPrefKey, string.Join(",", unlockedIds));
        PlayerPrefs.SetInt(PointsPrefKey, skillPoints);
    }
}
