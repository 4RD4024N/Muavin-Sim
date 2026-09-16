using UnityEngine;

[CreateAssetMenu(menuName = "Skills/Skill Tree")]
public class SkillTreeData : ScriptableObject
{
    public SkillNodeDefinition[] nodes;
}
