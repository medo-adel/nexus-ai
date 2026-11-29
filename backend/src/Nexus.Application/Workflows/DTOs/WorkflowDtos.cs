using System.Text.Json;
using System.Text.Json.Serialization;
using Nexus.Domain.Workflows;

namespace Nexus.Application.Workflows.DTOs;

/// <summary>Workflow definition DTO (contract §8.1).</summary>
public sealed record WorkflowDefinitionDto(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string? Description,
    string Status,
    int Version,
    string Mode,
    IReadOnlyList<WorkflowStepDto> Steps,
    WorkflowLimitsDto Limits,
    string OnApprovalExpired,
    bool RequiresApproval,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    Guid? CreatedBy);

public sealed record WorkflowStepDto(
    string Id,
    string Name,
    Guid? AgentId,
    string AgentType,
    IReadOnlyList<string> DependsOn,
    JsonElement? Input,
    bool RequiresApproval,
    bool RequiresTwoApprovals,
    string ApprovalKind,
    int? TimeoutSeconds,
    int MaxRetries,
    WorkflowStepConditionDto? Condition);

public sealed record WorkflowStepConditionDto(string Step, string Field, [property: JsonPropertyName("equals")] JsonElement EqualsValue);

public sealed record WorkflowLimitsDto(int MaxExecutionTimeSeconds, int MaxIterations);

/// <summary>Workflow instance DTO (entities §7.2; no contract endpoint in Phase 6).</summary>
public sealed record WorkflowDto(
    Guid Id,
    Guid OrganizationId,
    Guid WorkflowDefinitionId,
    string Name,
    string Status,
    string? ScheduleCron,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

/// <summary>Request model for create / full update (PUT) of a definition (contract §8.3/§8.5).</summary>
public sealed record WorkflowDefinitionUpsertModel(
    string Name,
    string? Description,
    string Status,
    string Mode,
    IReadOnlyList<WorkflowStepModel> Steps,
    int MaxExecutionTimeSeconds,
    int MaxIterations,
    string OnApprovalExpired,
    bool RequiresApproval);

/// <summary>Request model for PATCH (contract §8.6): name, description, status only.</summary>
public sealed record WorkflowDefinitionPatchModel(
    string? Name,
    string? Description,
    string? Status);

/// <summary>Request model for execute (contract §9.3).</summary>
public sealed record WorkflowExecuteModel(
    JsonElement? Input,
    string? Priority);

public static class WorkflowMapper
{
    public static WorkflowDefinitionDto ToDto(WorkflowDefinition definition)
    {
        var model = WorkflowDefinitionParser.Parse(definition.DefinitionJson);
        return new WorkflowDefinitionDto(
            definition.Id,
            definition.OrganizationId,
            definition.Name,
            definition.Description,
            WorkflowDefinitionStatuses.ToContractName(definition.Status),
            definition.Version,
            model.Mode,
            model.Steps.Select(ToDto).ToList(),
            new WorkflowLimitsDto(model.MaxExecutionTimeSeconds, model.MaxIterations),
            model.OnApprovalExpired,
            model.RequiresApproval,
            definition.CreatedAt,
            definition.UpdatedAt,
            definition.CreatedBy);
    }

    public static WorkflowStepDto ToDto(WorkflowStepModel step) => new(
        step.Id,
        step.Name,
        step.AgentId,
        step.AgentType.ToLowerInvariant(),
        step.DependsOn,
        step.Input,
        step.RequiresApproval,
        step.RequiresTwoApprovals,
        step.ApprovalKind,
        step.TimeoutSeconds,
        step.MaxRetries,
        step.Condition is null ? null : new WorkflowStepConditionDto(step.Condition.Step, step.Condition.Field, step.Condition.EqualsValue));

    public static WorkflowDto ToDto(Workflow workflow) => new(
        workflow.Id,
        workflow.OrganizationId,
        workflow.WorkflowDefinitionId,
        workflow.Name,
        WorkflowStatuses.ToContractName(workflow.Status),
        workflow.ScheduleCron,
        workflow.CreatedAt,
        workflow.UpdatedAt);
}

/// <summary>
/// Parses + serialises workflow definition JSON. The canonical shape
/// stored in <c>definition_json</c> is:
/// <code>{ "mode", "steps": [ { "id","name","agentId","agentType",
/// "dependsOn","input","requiresApproval","requiresTwoApprovals",
/// "approvalKind","timeoutSeconds","maxRetries","condition":
/// { "step","field","equals" } } ], "limits":
/// { "maxExecutionTimeSeconds","maxIterations" },
/// "on_approval_expired","requires_approval" }</code>
/// The same shape is what the AI service receives in
/// <c>execution.start</c> as <c>workflowDefinition</c>.
/// </summary>
public static class WorkflowDefinitionParser
{
    public static WorkflowDefinitionModel Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Parse(doc.RootElement);
    }

    public static WorkflowDefinitionModel Parse(JsonElement root)
    {
        var mode = GetString(root, "mode") ?? WorkflowModes.Sequential;
        var steps = new List<WorkflowStepModel>();
        if (root.TryGetProperty("steps", out var stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var stepEl in stepsEl.EnumerateArray())
            {
                WorkflowStepConditionModel? condition = null;
                if (stepEl.TryGetProperty("condition", out var condEl) && condEl.ValueKind == JsonValueKind.Object)
                {
                    JsonElement equals;
                    if (condEl.TryGetProperty("equals", out var eq))
                    {
                        equals = eq.Clone();
                    }
                    else
                    {
                        using var nullDoc = JsonDocument.Parse("null");
                        equals = nullDoc.RootElement.Clone();
                    }

                    condition = new WorkflowStepConditionModel(
                        GetString(condEl, "step") ?? string.Empty,
                        GetString(condEl, "field") ?? string.Empty,
                        equals);
                }

                var dependsOn = new List<string>();
                if (stepEl.TryGetProperty("dependsOn", out var depsEl) && depsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var dep in depsEl.EnumerateArray())
                    {
                        if (dep.ValueKind == JsonValueKind.String)
                        {
                            dependsOn.Add(dep.GetString()!);
                        }
                    }
                }

                var agentTypeRaw = GetString(stepEl, "agentType") ?? string.Empty;
                var agentType = Nexus.Domain.Agents.AgentTypes.FromContractName(agentTypeRaw) ?? agentTypeRaw;
                Guid? agentId = null;
                if (stepEl.TryGetProperty("agentId", out var agentIdEl)
                    && agentIdEl.ValueKind == JsonValueKind.String
                    && Guid.TryParse(agentIdEl.GetString(), out var parsed))
                {
                    agentId = parsed;
                }

                var approvalKind = GetString(stepEl, "approvalKind") ?? Nexus.Domain.Approvals.ApprovalKinds.Standard;
                var requiresTwo = stepEl.TryGetProperty("requiresTwoApprovals", out var r2)
                    && r2.ValueKind == JsonValueKind.True;
                if (Nexus.Domain.Approvals.ApprovalKinds.RequiresTwoApprovers(approvalKind))
                {
                    requiresTwo = true;
                }

                steps.Add(new WorkflowStepModel(
                    GetString(stepEl, "id") ?? string.Empty,
                    GetString(stepEl, "name") ?? string.Empty,
                    agentId,
                    agentType,
                    dependsOn,
                    stepEl.TryGetProperty("input", out var input) ? input.Clone() : null,
                    stepEl.TryGetProperty("requiresApproval", out var ra) && ra.ValueKind == JsonValueKind.True,
                    requiresTwo,
                    approvalKind,
                    stepEl.TryGetProperty("timeoutSeconds", out var ts) && ts.ValueKind == JsonValueKind.Number ? ts.GetInt32() : null,
                    stepEl.TryGetProperty("maxRetries", out var mr) && mr.ValueKind == JsonValueKind.Number ? mr.GetInt32() : 0,
                    condition));
            }
        }

        var limits = root.TryGetProperty("limits", out var limitsEl) && limitsEl.ValueKind == JsonValueKind.Object
            ? limitsEl
            : default;
        return new WorkflowDefinitionModel(
            GetString(root, "name") ?? string.Empty,
            mode,
            steps,
            limits.ValueKind == JsonValueKind.Object && limits.TryGetProperty("maxExecutionTimeSeconds", out var maxTime)
                ? maxTime.GetInt32()
                : 3600,
            limits.ValueKind == JsonValueKind.Object && limits.TryGetProperty("maxIterations", out var maxIter)
                ? maxIter.GetInt32()
                : 50,
            GetString(root, "on_approval_expired") ?? GetString(root, "onApprovalExpired") ?? OnApprovalExpiredOptions.Cancel,
            root.TryGetProperty("requires_approval", out var reqA) && reqA.ValueKind == JsonValueKind.True
                || root.TryGetProperty("requiresApproval", out var reqB) && reqB.ValueKind == JsonValueKind.True);
    }

    /// <summary>Serialises a model to the canonical definition_json shape.</summary>
    public static string Serialize(WorkflowDefinitionModel model)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("name", model.Name);
            writer.WriteString("mode", model.Mode);
            writer.WriteStartArray("steps");
            foreach (var step in model.Steps)
            {
                writer.WriteStartObject();
                writer.WriteString("id", step.Id);
                writer.WriteString("name", step.Name);
                if (step.AgentId is not null)
                {
                    writer.WriteString("agentId", step.AgentId.Value.ToString());
                }

                writer.WriteString("agentType", step.AgentType.ToLowerInvariant());
                writer.WriteStartArray("dependsOn");
                foreach (var dep in step.DependsOn)
                {
                    writer.WriteStringValue(dep);
                }

                writer.WriteEndArray();
                if (step.Input is not null)
                {
                    writer.WritePropertyName("input");
                    step.Input.Value.WriteTo(writer);
                }

                writer.WriteBoolean("requiresApproval", step.RequiresApproval);
                writer.WriteBoolean("requiresTwoApprovals", step.RequiresTwoApprovals);
                writer.WriteString("approvalKind", step.ApprovalKind);
                if (step.TimeoutSeconds is not null)
                {
                    writer.WriteNumber("timeoutSeconds", step.TimeoutSeconds.Value);
                }

                writer.WriteNumber("maxRetries", step.MaxRetries);
                if (step.Condition is not null)
                {
                    writer.WriteStartObject("condition");
                    writer.WriteString("step", step.Condition.Step);
                    writer.WriteString("field", step.Condition.Field);
                    writer.WritePropertyName("equals");
                    step.Condition.EqualsValue.WriteTo(writer);
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartObject("limits");
            writer.WriteNumber("maxExecutionTimeSeconds", model.MaxExecutionTimeSeconds);
            writer.WriteNumber("maxIterations", model.MaxIterations);
            writer.WriteEndObject();
            writer.WriteString("onApprovalExpired", model.OnApprovalExpired);
            writer.WriteBoolean("requiresApproval", model.RequiresApproval);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Builds the model the AI service expects in execution.start.</summary>
    public static WorkflowDefinitionModel FromUpsert(WorkflowDefinitionUpsertModel upsert) => new(
        upsert.Name,
        upsert.Mode,
        upsert.Steps,
        upsert.MaxExecutionTimeSeconds,
        upsert.MaxIterations,
        upsert.OnApprovalExpired,
        upsert.RequiresApproval);

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
