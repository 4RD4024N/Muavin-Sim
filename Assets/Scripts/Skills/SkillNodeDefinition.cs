using UnityEngine;

[System.Serializable]
public class SkillNodeDefinition
{
    public string id;
    public string displayName;
    [TextArea] public string description;

    // Anchored position within the skill tree's TreeArea (centered pivot), used both to
    // place the node's button and to draw connector lines to its prerequisites.
    public Vector2 position;

    public string[] prerequisiteIds;

    // Skill points required to unlock this node. 0 for a free entry-point node (e.g. a
    // tree's root) that just needs a click.
    public int cost = 1;
}
