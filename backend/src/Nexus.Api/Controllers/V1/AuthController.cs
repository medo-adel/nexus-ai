using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nexus.Application.Common.Interfaces;
using Nexus.Application.Identity.Commands;
using Nexus.Application.Identity.Queries;

namespace Nexus.Api.Controllers.V1;

/// <summary>Identity — Auth (docs/api/01-rest-api-contracts.md §4).</summary>
[Route("api/v1/auth")]
public sealed class AuthController : ApiControllerBase
{
    private readonly IMediator _mediator;
    private readonly ICurrentTenant _tenant;

    public AuthController(IMediator mediator, ICurrentTenant tenant)
    {
        _mediator = mediator;
        _tenant = tenant;
    }

    public sealed record LoginRequest(string Email, string Password, Guid? OrganizationId);
    public sealed record RefreshRequest(string RefreshToken);
    public sealed record LogoutRequest(string RefreshToken);
    public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
    public sealed record ForgotPasswordRequest(string Email);
    public sealed record ResetPasswordRequest(string Token, string NewPassword);

    /// <summary>POST /api/v1/auth/login (§4.1). No JWT required. Rate-limited (stricter).</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(
            new LoginCommand(request.Email, request.Password, request.OrganizationId, ClientIp()), ct);
        return FromResult(result);
    }

    /// <summary>POST /api/v1/auth/refresh (§4.2). Rotates the refresh token.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new RefreshTokenCommand(request.RefreshToken, ClientIp()), ct);
        return FromResult(result);
    }

    /// <summary>POST /api/v1/auth/logout (§4.3). Revokes the presented refresh token.</summary>
    [HttpPost("logout")]
    [Authorize]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest request, CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(new LogoutCommand(_tenant.UserId.Value, request.RefreshToken, ClientIp()), ct);
        return FromResult(result);
    }

    /// <summary>POST /api/v1/auth/logout-all (§4.4). Revokes every refresh token of the user.</summary>
    [HttpPost("logout-all")]
    [Authorize]
    public async Task<IActionResult> LogoutAll(CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(new LogoutAllCommand(_tenant.UserId.Value, ClientIp()), ct);
        return FromResult(result);
    }

    /// <summary>POST /api/v1/auth/change-password (§4.5).</summary>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        if (_tenant.UserId is null)
        {
            return ErrorResult("unauthorized", "Authentication required.");
        }

        var result = await _mediator.Send(
            new ChangePasswordCommand(_tenant.UserId.Value, request.CurrentPassword, request.NewPassword), ct);
        return FromResult(result);
    }

    /// <summary>POST /api/v1/auth/forgot-password (§4.6). Always 202, same message.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new ForgotPasswordCommand(request.Email), ct);
        return FromResult(result, message => StatusCode(StatusCodes.Status202Accepted, new { message }));
    }

    /// <summary>POST /api/v1/auth/reset-password (§4.7).</summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken ct)
    {
        var result = await _mediator.Send(new ResetPasswordCommand(request.Token, request.NewPassword), ct);
        return FromResult(result);
    }

    /// <summary>GET /api/v1/auth/me (§4.8).</summary>
    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var result = await _mediator.Send(new GetCurrentUserQuery(), ct);
        return FromResult(result);
    }
}
