using AIThread.Common.DTOs;
using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;
using Microsoft.EntityFrameworkCore;

namespace AIThread.Service.Implementations;

public sealed partial class NodeService
{
    private async Task<NodeGroupDto?> SaveGroupAsync(Guid? id, SaveNodeGroupRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();
        var notes = request.Notes?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 100)
            throw new AppValidationException(Lang.T("Isi nama grup, maksimal 100 karakter.", "Enter a group name of up to 100 characters."));
        if (notes?.Length > 1000)
            throw new AppValidationException(Lang.T("Catatan grup maksimal 1.000 karakter.", "Group notes can have up to 1,000 characters."));
        if (request.Members is not { Count: > 0 } || request.Members.Any(m => m is null))
            throw new AppValidationException(Lang.T("Pilih minimal satu node.", "Select at least one node."));
        var members = request.Members.Select(m => m.NodeId).ToHashSet();
        if (members.Count != request.Members.Count)
            throw new AppValidationException(Lang.T("Node yang sama hanya boleh dipilih sekali.", "Select each node only once."));
        var skillIds = request.SkillIds.Distinct().ToArray();
        if (skillIds.Length > MaxSkillsPerNode)
            throw new AppValidationException(Lang.T($"Pilih maksimal {MaxSkillsPerNode} skill grup.", $"Select up to {MaxSkillsPerNode} group skills."));

        using var lease = await LockConfigurationAsync(cancellationToken);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var group = id.HasValue ? await db.NodeGroups.Include(g => g.Members).Include(g => g.Skills).AsSplitQuery()
            .SingleOrDefaultAsync(g => g.Id == id, cancellationToken) : new NodeGroup();
        if (group is null) return null;
        var names = await db.NodeGroups.Where(g => g.Id != group.Id).Select(g => g.Name).ToListAsync(cancellationToken);
        if (names.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new AppValidationException(Lang.T("Nama grup sudah digunakan.", "This group name is already in use."));
        var active = id.HasValue && await ActiveGroupIdAsync(db, cancellationToken) == id;
        await ValidateMembersAsync(db, members, skillIds, active, cancellationToken);
        var skills = await db.Skills.Where(s => skillIds.Contains(s.Id))
            .Select(s => new NodeSkillDto(s.Id, s.Name, s.Description, s.SkillSource!.Name)).ToDictionaryAsync(s => s.Id, cancellationToken);
        if (skills.Count != skillIds.Length)
            throw new AppValidationException(Lang.T("Skill grup tidak ditemukan. Periksa gudang skill.", "A group skill was not found. Check the skill store."));

        group.Name = name;
        group.Notes = string.IsNullOrEmpty(notes) ? null : notes;
        group.Members.RemoveAll(m => !members.Contains(m.NodeId));
        var existing = group.Members.ToDictionary(m => m.NodeId);
        foreach (var member in request.Members)
        {
            if (existing.TryGetValue(member.NodeId, out var entry)) entry.Priority = member.Priority;
            else group.Members.Add(new NodeGroupMember { NodeId = member.NodeId, Priority = member.Priority });
        }
        group.Skills.RemoveAll(s => !skillIds.Contains(s.SkillId));
        for (var order = 0; order < skillIds.Length; order++)
        {
            var skillId = skillIds[order];
            var entry = group.Skills.FirstOrDefault(s => s.SkillId == skillId);
            if (entry is null) group.Skills.Add(new NodeGroupSkill { SkillId = skillId, Order = order });
            else entry.Order = order;
        }
        if (id.HasValue) group.UpdatedAt = DateTime.UtcNow;
        else db.NodeGroups.Add(group);
        await db.SaveChangesAsync(cancellationToken);
        eventBus.Publish(AppEvent.Create(AppEventTypes.NodeChanged, new { group.Id, action = "group.saved" }));
        activityLog.Info("node", Lang.T($"Grup '{name}' disimpan: {members.Count} node, {skills.Count} skill bersama.",
            $"Group '{name}' saved: {members.Count} nodes, {skills.Count} shared skills."));
        return new NodeGroupDto(group.Id, name, group.Notes, active, request.Members, skillIds.Select(key => skills[key]).ToArray());
    }
}
