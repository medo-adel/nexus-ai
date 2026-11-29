using System.Text.Json;
using System.Text.Json.Serialization;
using Nexus.Domain.Agents;
using Nexus.Domain.Approvals;

namespace Nexus.Domain.Workflows;

/// <summary>One step of a workflow definition, as parsed from definition_json.</summary>
public sealed record WorkflowStepModel(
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
    WorkflowStepConditionModel? Condition);

/// <summary>Conditional routing for a step: run only when the named step's field equals the value.</summary>
/// <remarks>Named <c>EqualsValue</c> (not <c>Equals</c>) because a record
/// positional parameter named <c>Equals</c> collides with
/// <c>object.Equals</c> and fails with CS8866. The JSON name stays
/// <c>equals</c> via <see cref="JsonPropertyNameAttribute"/>.</remarks>
public sealed record WorkflowStepConditionModel(string Step, string Field, [property: JsonPropertyName("equals")] JsonElement EqualsValue);

/// <summary>A parsed workflow definition (the shape of definition_json).</summary>
public sealed record WorkflowDefinitionModel(
    string Name,
    string Mode,
    IReadOnlyList<WorkflowStepModel> Steps,
    int MaxExecutionTimeSeconds,
    int MaxIterations,
    string OnApprovalExpired,
    bool RequiresApproval);

/// <summary>
/// Pure structural validation of a workflow definition (mirrors the
/// Python <c>validate_workflow_definition</c> in
/// ai-service/app/graph/workflow.py — same rules, same error codes, so
/// a definition rejected by .NET is rejected the same way by the AI
/// service). No database access: agent EXISTENCE / active status is
/// checked by the Application handler (needs the repository); this
/// helper checks the agent TYPE is one of the nine known types.
/// </summary>
public static class WorkflowStructure
{
    public sealed record ValidationError(string Code, string Message);

    public static IReadOnlyList<ValidationError> Validate(WorkflowDefinitionModel definition)
    {
        var errors = new List<ValidationError>();

        if (string.IsNullOrWhiteSpace(definition.Name))
        {
            errors.Add(new("invalid_definition", "Workflow name is required."));
        }

        if (!WorkflowModes.All.Contains(definition.Mode))
        {
            errors.Add(new("invalid_mode", $"Mode must be one of: {string.Join(", ", WorkflowModes.All)}."));
        }

        if (definition.Steps.Count == 0)
        {
            errors.Add(new("empty_workflow", "A workflow must have at least one step."));
            return errors;
        }

        if (definition.MaxExecutionTimeSeconds <= 0)
        {
            errors.Add(new("invalid_limits", "maxExecutionTimeSeconds must be > 0."));
        }

        if (definition.MaxIterations <= 0)
        {
            errors.Add(new("invalid_limits", "maxIterations must be > 0."));
        }

        if (!OnApprovalExpiredOptions.All.Contains(definition.OnApprovalExpired))
        {
            errors.Add(new("invalid_on_approval_expired", "on_approval_expired must be Cancel or Pause."));
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in definition.Steps)
        {
            if (string.IsNullOrWhiteSpace(step.Id))
            {
                errors.Add(new("invalid_step", "Every step must have an id."));
                continue;
            }

            if (!seenIds.Add(step.Id))
            {
                errors.Add(new("duplicate_step_id", $"Duplicate step id: {step.Id}."));
            }

            if (string.IsNullOrWhiteSpace(step.Name))
            {
                errors.Add(new("invalid_step", $"Step {step.Id} must have a name."));
            }

            if (!AgentTypes.All.Contains(step.AgentType))
            {
                errors.Add(new("unknown_agent", $"Step {step.Id} names unknown agent type '{step.AgentType}'."));
            }

            if (step.TimeoutSeconds is <= 0)
            {
                errors.Add(new("invalid_step", $"Step {step.Id}: timeoutSeconds must be > 0 when set."));
            }

            if (step.MaxRetries < 0)
            {
                errors.Add(new("invalid_step", $"Step {step.Id}: maxRetries must be >= 0."));
            }

            if (!ApprovalKinds.All.Contains(step.ApprovalKind))
            {
                errors.Add(new("invalid_step", $"Step {step.Id}: approvalKind must be standard, financial or delete."));
            }

            if (step.RequiresTwoApprovals && !ApprovalKinds.RequiresTwoApprovers(step.ApprovalKind))
            {
                errors.Add(new(
                    "invalid_step",
                    $"Step {step.Id}: requiresTwoApprovals needs approvalKind financial or delete."));
            }

            if (step.Condition is not null && !seenIds.Contains(step.Condition.Step) && !definition.Steps.Any(s => s.Id == step.Condition.Step))
            {
                errors.Add(new("unknown_dependency", $"Step {step.Id}: condition refers to unknown step '{step.Condition.Step}'."));
            }
        }

        var ids = definition.Steps.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var step in definition.Steps)
        {
            foreach (var dep in step.DependsOn)
            {
                if (!ids.Contains(dep))
                {
                    errors.Add(new("unknown_dependency", $"Step {step.Id} depends on unknown step '{dep}'."));
                }
                else if (dep == step.Id)
                {
                    errors.Add(new("dependency_cycle", $"Step {step.Id} depends on itself."));
                }
            }
        }

        var idsAreUnique = definition.Steps.Select(s => s.Id).Distinct().Count() == definition.Steps.Count;
        if (idsAreUnique && HasCycle(definition.Steps))
        {
            errors.Add(new("dependency_cycle", "dependsOn contains a cycle."));
        }

        if (definition.Mode == WorkflowModes.Sequential
            && idsAreUnique
            && !IsSingleChain(definition.Steps))
        {
            errors.Add(new(
                "mode_mismatch",
                "Sequential mode requires a single chain: the first step has no dependencies and each later step depends only on the previous step."));
        }

        return errors;
    }

    /// <summary>Topological order (Kahn); empty when the graph has a cycle or duplicate step ids.</summary>
    public static IReadOnlyList<string> TopologicalOrder(IReadOnlyList<WorkflowStepModel> steps)
    {
        var inDegree = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            if (!inDegree.TryAdd(step.Id, 0))
            {
                return Array.Empty<string>(); // duplicate step id: not orderable
            }
        }
        var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            foreach (var dep in step.DependsOn)
            {
                if (!inDegree.ContainsKey(dep))
                {
                    continue;
                }

                inDegree[step.Id]++;
                if (!dependents.TryGetValue(dep, out var list))
                {
                    dependents[dep] = list = new List<string>();
                }

                list.Add(step.Id);
            }
        }

        var queue = new Queue<string>(steps.Where(s => inDegree[s.Id] == 0).Select(s => s.Id));
        var order = new List<string>();
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            order.Add(id);
            if (!dependents.TryGetValue(id, out var next))
            {
                continue;
            }

            foreach (var dep in next)
            {
                if (--inDegree[dep] == 0)
                {
                    queue.Enqueue(dep);
                }
            }
        }

        return order.Count == steps.Count ? order : Array.Empty<string>();
    }

    private static bool HasCycle(IReadOnlyList<WorkflowStepModel> steps) =>
        steps.Count > 0 && TopologicalOrder(steps).Count == 0;

    private static bool IsSingleChain(IReadOnlyList<WorkflowStepModel> steps)
    {
        var order = TopologicalOrder(steps);
        if (order.Count != steps.Count)
        {
            return false;
        }

        var byId = steps.ToDictionary(s => s.Id, StringComparer.Ordinal);
        for (var i = 0; i < order.Count; i++)
        {
            var deps = byId[order[i]].DependsOn;
            if (i == 0)
            {
                if (deps.Count != 0)
                {
                    return false;
                }
            }
            else if (deps.Count != 1 || deps[0] != order[i - 1])
            {
                return false;
            }
        }

        return true;
    }
}
