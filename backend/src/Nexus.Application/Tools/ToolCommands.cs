using System.Text.Json;
using FluentValidation;
using MediatR;
using Nexus.Application.Agents.DTOs;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Domain.Agents;

namespace Nexus.Application.Tools;

/// <summary>
/// Tools list + configure (docs/api/01-rest-api-contracts.md §7).
/// Tools are configuration + permission records, never an execution API.
/// </summary>
public sealed record ListToolsQuery(Guid OrganizationId)
    : IRequest<Result<IReadOnlyList<ToolDto>>>;

public sealed record ConfigureToolCommand(
    Guid OrganizationId,
    string ToolCode,
    bool? Enabled,
    IDictionary<string, object?>? Config,
    Guid? UserId = null)
    : IRequest<Result<ToolDto>>;

public sealed class ConfigureToolCommandValidator : AbstractValidator<ConfigureToolCommand>
{
    public ConfigureToolCommandValidator()
    {
        RuleFor(x => x.ToolCode)
            .Must(code => ToolCodes.All.Contains(code))
            .WithMessage("Unknown tool. Only web_search, email and database_readonly exist in v1.");
    }
}

public sealed class ListToolsQueryHandler : IRequestHandler<ListToolsQuery, Result<IReadOnlyList<ToolDto>>>
{
    private readonly IRepository<Tool> _tools;
    private readonly IRepository<OrganizationToolSetting> _settings;
    private readonly IRepository<ToolPermission> _permissions;
    private readonly IRepository<Agent> _agents;

    public ListToolsQueryHandler(
        IRepository<Tool> tools,
        IRepository<OrganizationToolSetting> settings,
        IRepository<ToolPermission> permissions,
        IRepository<Agent> agents)
    {
        _tools = tools;
        _settings = settings;
        _permissions = permissions;
        _agents = agents;
    }

    public async Task<Result<IReadOnlyList<ToolDto>>> Handle(ListToolsQuery request, CancellationToken ct)
    {
        var tools = await _tools.ListAsync(null, 1, 50, cancellationToken: ct);
        var settings = await _settings.ListAsync(
            s => s.OrganizationId == request.OrganizationId, 1, 50, cancellationToken: ct);
        var settingByCode = settings.Items.ToDictionary(s => s.ToolCode, s => s);
        var grants = await _permissions.ListAsync(
            p => p.OrganizationId == request.OrganizationId && p.IsAllowed, 1, 500, cancellationToken: ct);
        var agents = await _agents.ListAsync(
            a => a.OrganizationId == request.OrganizationId, 1, 50, cancellationToken: ct);
        var typeByAgentId = agents.Items.ToDictionary(a => a.Id, a => a.AgentType);

        var result = new List<ToolDto>();
        foreach (var code in ToolCodes.All)
        {
            var tool = tools.Items.FirstOrDefault(t => t.Code == code);
            if (tool is null)
            {
                continue;
            }

            var setting = settingByCode.GetValueOrDefault(code);
            var enabled = setting?.IsEnabled ?? true;
            IDictionary<string, object?>? config = null;
            if (setting?.ConfigJson is not null)
            {
                try
                {
                    config = JsonSerializer.Deserialize<Dictionary<string, object?>>(setting.ConfigJson);
                }
                catch (JsonException)
                {
                    config = null;
                }
            }

            // Allowed agent types: from the org's grants where present,
            // otherwise the static defaults (an org with no agents yet).
            var grantedTypes = grants.Items
                .Where(p => p.ToolId == tool.Id && typeByAgentId.TryGetValue(p.AgentId, out _))
                .Select(p => AgentTypes.ToContractName(typeByAgentId[p.AgentId]))
                .Distinct()
                .OrderBy(n => n)
                .ToList();
            var allowed = grantedTypes.Count > 0
                ? grantedTypes
                : Agents.AgentMapper.DefaultAllowedAgentTypes(code);

            result.Add(new ToolDto(
                tool.Code,
                tool.Name,
                tool.Description ?? ToolCodes.Description(code),
                enabled,
                config,
                allowed));
        }

        return Result<IReadOnlyList<ToolDto>>.Success(result);
    }
}

public sealed class ConfigureToolCommandHandler : IRequestHandler<ConfigureToolCommand, Result<ToolDto>>
{
    private readonly IRepository<Tool> _tools;
    private readonly IRepository<OrganizationToolSetting> _settings;
    private readonly IAuditLogWriter _audit;

    public ConfigureToolCommandHandler(
        IRepository<Tool> tools,
        IRepository<OrganizationToolSetting> settings,
        IAuditLogWriter audit)
    {
        _tools = tools;
        _settings = settings;
        _audit = audit;
    }

    public async Task<Result<ToolDto>> Handle(ConfigureToolCommand request, CancellationToken ct)
    {
        var tool = await _tools.FirstOrDefaultAsync(t => t.Code == request.ToolCode, ct);
        if (tool is null)
        {
            return Result<ToolDto>.NotFound("Tool not found.");
        }

        // Config validation per tool (§7.3: 422 on invalid config).
        if (request.Config is not null)
        {
            var error = ValidateConfig(request.ToolCode, request.Config);
            if (error is not null)
            {
                return Result<ToolDto>.Failure("unprocessable", error);
            }
        }

        var setting = await _settings.FirstOrDefaultAsync(
            s => s.OrganizationId == request.OrganizationId && s.ToolCode == request.ToolCode, ct);
        if (setting is null)
        {
            setting = new OrganizationToolSetting
            {
                OrganizationId = request.OrganizationId,
                ToolCode = request.ToolCode,
                IsEnabled = request.Enabled ?? true,
                ConfigJson = request.Config is null ? null : JsonSerializer.Serialize(request.Config),
                CreatedBy = request.UserId,
            };
            await _settings.AddAsync(setting, ct);
        }
        else
        {
            if (request.Enabled.HasValue)
            {
                setting.IsEnabled = request.Enabled.Value;
            }

            if (request.Config is not null)
            {
                setting.ConfigJson = JsonSerializer.Serialize(request.Config);
            }

            setting.UpdatedAt = DateTime.UtcNow;
            setting.UpdatedBy = request.UserId;
            _settings.Update(setting);
        }

        await _settings.SaveChangesAsync(ct);

        // Phase 8 audit completeness: tool configuration was never written.
        // NOTE: "tool.configured" is NOT in the contract §14.2 fixed action
        // set (the contract lists no tool action at all) — the value is
        // recorded here because enabling/disabling a tool org-wide is a
        // sensitive action, and the §14.2 set needs an amendment to include
        // it. See docs/handover/phase8.md.
        await _audit.WriteAsync(
            "tool.configured", request.OrganizationId, request.UserId,
            entityType: "Tool", entityId: tool.Id,
            detailsJson: JsonSerializer.Serialize(new
            {
                tool = tool.Code,
                enabled = setting.IsEnabled,
                hasConfig = request.Config is not null,
            }),
            cancellationToken: ct);

        IDictionary<string, object?>? config = null;
        if (setting.ConfigJson is not null)
        {
            config = JsonSerializer.Deserialize<Dictionary<string, object?>>(setting.ConfigJson);
        }

        return Result<ToolDto>.Success(new ToolDto(
            tool.Code,
            tool.Name,
            tool.Description ?? ToolCodes.Description(tool.Code),
            setting.IsEnabled,
            config,
            Agents.AgentMapper.DefaultAllowedAgentTypes(tool.Code)));
    }

    private static string? ValidateConfig(string toolCode, IDictionary<string, object?> config)
    {
        if (toolCode == ToolCodes.WebSearch && config.TryGetValue("maxResults", out var maxResults))
        {
            var ok = maxResults is JsonElement element
                ? element.ValueKind == JsonValueKind.Number && element.GetInt32() is >= 1 and <= 10
                : maxResults is int i && i is >= 1 and <= 10
                || maxResults is long l && l is >= 1 and <= 10;
            if (!ok)
            {
                return "config.maxResults must be an integer between 1 and 10.";
            }
        }

        return null;
    }
}
