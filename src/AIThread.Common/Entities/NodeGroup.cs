namespace AIThread.Common.Entities;

// A reusable pipeline selection. The nodes retain their own manual state, priority and personal skills.
public sealed class NodeGroup : BaseEntity
{
    public string Name { get; set; } = string.Empty;
    public string? Notes { get; set; }
    public List<NodeGroupMember> Members { get; set; } = [];
    public List<NodeGroupSkill> Skills { get; set; } = [];
}

public sealed class NodeGroupMember
{
    public Guid GroupId { get; set; }
    public Guid NodeId { get; set; }
    public int Priority { get; set; }
}

public sealed class NodeGroupSkill
{
    public Guid GroupId { get; set; }
    public NodeGroup? Group { get; set; }
    public Guid SkillId { get; set; }
    public Skill? Skill { get; set; }
    public int Order { get; set; }
}
