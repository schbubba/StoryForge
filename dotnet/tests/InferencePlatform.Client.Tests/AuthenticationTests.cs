using System.Net;

namespace InferencePlatform.Client.Tests;

public sealed class AuthenticationTests
{
    private const string Token = "inf_testkey_secretvalue";

    [Fact]
    public async Task Sends_the_configured_bearer_token_on_every_request()
    {
        var (client, handler) = TestClient.Create(options => options.BearerToken = Token);
        handler.Json(HttpStatusCode.OK, """{ "providers": [] }""");
        handler.Json(HttpStatusCode.OK, """{ "models": [], "count": 0 }""");

        await client.ListProvidersAsync();
        await client.ListModelsAsync();

        Assert.Equal(2, handler.Requests.Count);
        foreach (var request in handler.Requests)
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(Token, request.Headers.Authorization?.Parameter);
        }
    }

    [Fact]
    public async Task Omits_authorization_when_no_token_is_configured()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, """{ "providers": [] }""");

        await client.ListProvidersAsync();

        Assert.Null(Assert.Single(handler.Requests).Headers.Authorization);
    }
}
