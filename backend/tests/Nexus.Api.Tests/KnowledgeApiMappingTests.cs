using Xunit;
using Microsoft.AspNetCore.Mvc;
using Nexus.Api.Controllers.V1;

namespace Nexus.Api.Tests;

/// <summary>
/// Phase 5: the error-code → HTTP-status mapping the knowledge endpoints
/// rely on (ApiControllerBase.ErrorResult). The handlers return these
/// codes; this test proves the controller turns them into the contract's
/// statuses (422 no indexed docs, 413 oversize, 415 unsupported type)
/// without needing a live server.
/// </summary>
public sealed class KnowledgeApiMappingTests
{
    private sealed class TestController : ApiControllerBase
    {
        public IActionResult Map(string code, string message) => ErrorResult(code, message);
    }

    private static int StatusOf(string code)
    {
        var controller = new TestController();
        var result = controller.Map(code, "test");
        return ((ObjectResult)result).StatusCode!.Value;
    }

    [Fact]
    public void ErrorMapping_Unprocessable_Is422()
    {
        Assert.Equal(422, StatusOf("unprocessable"));
    }

    [Fact]
    public void ErrorMapping_FileTooLarge_Is413()
    {
        Assert.Equal(413, StatusOf("file_too_large"));
    }

    [Fact]
    public void ErrorMapping_UnsupportedMediaType_Is415()
    {
        Assert.Equal(415, StatusOf("unsupported_media_type"));
    }

    [Fact]
    public void ErrorMapping_NotFound_Is404_AndConflict_Is409()
    {
        Assert.Equal(404, StatusOf("not_found"));
        Assert.Equal(409, StatusOf("conflict"));
    }
}
