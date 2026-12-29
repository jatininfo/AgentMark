using Microsoft.AspNetCore.Http;
using TradingAgent.Domain.Configuration;
using TradingAgent.Host.Services;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class DashboardAuthTests
{
    [Fact]
    public void IsAuthorized_AllowsAllRequests_WhenTokenNotConfigured()
    {
        var opts = new DashboardOptions { AuthToken = "" };
        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/api/v1/overview";

        Assert.False(DashboardAuth.IsConfigured(opts));
        Assert.True(DashboardAuth.IsAuthorized(ctx.Request, opts));
    }

    [Fact]
    public void ValidateToken_HandlesExactMatchTrimAndMismatch()
    {
        Assert.True(DashboardAuth.ValidateToken("secret-123", "secret-123"));
        Assert.True(DashboardAuth.ValidateToken("  secret-123  ", "secret-123"));
        Assert.False(DashboardAuth.ValidateToken("wrong-123", "secret-123"));
        Assert.False(DashboardAuth.ValidateToken("short", "secret-123"));
        Assert.False(DashboardAuth.ValidateToken("", "secret-123"));
        Assert.False(DashboardAuth.ValidateToken(null, "secret-123"));
    }

    [Fact]
    public void IsAuthorized_AcceptsBearerHeader_AndCustomHeader()
    {
        var opts = new DashboardOptions { AuthToken = "my-strong-token" };

        var bearerCtx = new DefaultHttpContext();
        bearerCtx.Request.Path = "/api/v1/overview";
        bearerCtx.Request.Headers.Authorization = "Bearer my-strong-token";
        Assert.True(DashboardAuth.IsAuthorized(bearerCtx.Request, opts));

        var customCtx = new DefaultHttpContext();
        customCtx.Request.Path = "/api/v1/system/kill";
        customCtx.Request.Headers[DashboardAuth.HeaderName] = "my-strong-token";
        Assert.True(DashboardAuth.IsAuthorized(customCtx.Request, opts));

        var badCtx = new DefaultHttpContext();
        badCtx.Request.Path = "/api/v1/system/kill";
        badCtx.Request.Headers.Authorization = "Bearer wrong";
        Assert.False(DashboardAuth.IsAuthorized(badCtx.Request, opts));
    }

    [Fact]
    public void IsAuthorized_AcceptsCookie_AndAllowsQueryTokenOnlyOnStream()
    {
        var opts = new DashboardOptions { AuthToken = "stream-token" };

        var cookieCtx = new DefaultHttpContext();
        cookieCtx.Request.Path = "/api/v1/positions";
        cookieCtx.Request.Headers.Cookie = $"{DashboardAuth.CookieName}=stream-token";
        Assert.True(DashboardAuth.IsAuthorized(cookieCtx.Request, opts));

        var sseCtx = new DefaultHttpContext();
        sseCtx.Request.Path = "/api/v1/stream";
        sseCtx.Request.QueryString = new QueryString("?token=stream-token");
        Assert.True(DashboardAuth.IsAuthorized(sseCtx.Request, opts));

        var regularQueryCtx = new DefaultHttpContext();
        regularQueryCtx.Request.Path = "/api/v1/overview";
        regularQueryCtx.Request.QueryString = new QueryString("?token=stream-token");
        Assert.False(DashboardAuth.IsAuthorized(regularQueryCtx.Request, opts));
    }
}
