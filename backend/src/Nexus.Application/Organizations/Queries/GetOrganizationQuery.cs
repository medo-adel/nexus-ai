using MediatR;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Common.Models;
using Nexus.Application.Organizations.DTOs;
using Nexus.Domain.Organizations;

namespace Nexus.Application.Organizations.Queries;

/// <summary>GET /api/v1/organizations/{organizationId} (§5.2).</summary>
public sealed record GetOrganizationQuery(Guid OrganizationId) : IRequest<Result<OrganizationDto>>;

public sealed class GetOrganizationQueryHandler : IRequestHandler<GetOrganizationQuery, Result<OrganizationDto>>
{
    private readonly IRepository<Organization> _organizations;

    public GetOrganizationQueryHandler(IRepository<Organization> organizations)
    {
        _organizations = organizations;
    }

    public async Task<Result<OrganizationDto>> Handle(GetOrganizationQuery request, CancellationToken ct)
    {
        var organization = await _organizations.GetByIdAsync(request.OrganizationId, ct);
        if (organization is null)
        {
            return Result<OrganizationDto>.NotFound("Organization not found.");
        }

        return Result<OrganizationDto>.Success(OrganizationMapper.ToDto(organization));
    }
}
