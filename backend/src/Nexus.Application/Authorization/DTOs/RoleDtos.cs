namespace Nexus.Application.Authorization.DTOs;

/// <summary>One role with its permissions (§5.12). Owner reports ["*"].</summary>
public sealed record RoleDto(string Name, string? Description, bool IsSystem, IReadOnlyList<string> Permissions);
