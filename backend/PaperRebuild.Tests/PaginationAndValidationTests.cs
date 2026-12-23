using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PaperRebuild.Api.Middleware;
using PaperRebuild.Application.Abstractions;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.Validators;
using PaperRebuild.Domain.Common;

namespace PaperRebuild.Tests;

public sealed class PaginationAndValidationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public PaginationAndValidationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISystemStatusService>();
                services.AddScoped<ISystemStatusService, StubSystemStatusService>();
            });
        });
    }

    [Fact]
    public async Task PagedRequestValidator_RejectsOutOfRangeValues()
    {
        var validator = new PagedRequestValidator();

        var badPage = await validator.ValidateAsync(new PagedRequest(Page: 0, PageSize: 20));
        var badSize = await validator.ValidateAsync(new PagedRequest(Page: 1, PageSize: 101));
        var badSort = await validator.ValidateAsync(new PagedRequest(Page: 1, PageSize: 20, SortBy: "created_at;DROP"));
        var valid = await validator.ValidateAsync(new PagedRequest(Page: 2, PageSize: 50, SortBy: "created_at"));

        Assert.False(badPage.IsValid);
        Assert.False(badSize.IsValid);
        Assert.False(badSort.IsValid);
        Assert.True(valid.IsValid);
    }

    [Fact]
    public async Task DimensionsValidator_EnforcesCustomWidthAndHeight()
    {
        var validator = new DimensionsInputValidator();

        var missingCustom = await validator.ValidateAsync(new DimensionsInput("Custom", null, null));
        var invalidPreset = await validator.ValidateAsync(new DimensionsInput("B9", null, null));
        var validPreset = await validator.ValidateAsync(new DimensionsInput("A4", null, null));
        var validCustom = await validator.ValidateAsync(new DimensionsInput("Custom", 2480, 3508));

        Assert.False(missingCustom.IsValid);
        Assert.False(invalidPreset.IsValid);
        Assert.True(validPreset.IsValid);
        Assert.True(validCustom.IsValid);
    }

    [Fact]
    public async Task ConventionsEndpoint_ReturnsOkAndApiVersionHeader_WhenValid()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/v1/system/conventions?page=1&pageSize=25&sortBy=created_at");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.Contains("api-supported-versions"));
    }

    [Theory]
    [InlineData("/api/v1/system/conventions?page=0")]
    [InlineData("/api/v1/system/conventions?pageSize=250")]
    [InlineData("/api/v1/system/conventions?sortBy=bad$field")]
    [InlineData("/api/v1/system/conventions?sortDirection=NotAnEnum")]
    public async Task ConventionsEndpoint_ReturnsConsistent400Envelope_WhenInvalid(string url)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Correlation-ID", "val-corr-400");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var envelope = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        Assert.NotNull(envelope);
        Assert.Equal(ErrorCodes.ValidationError, envelope.ErrorCode);
        Assert.Equal(400, envelope.StatusCode);
        Assert.Equal("val-corr-400", envelope.CorrelationId);
        Assert.NotNull(envelope.Errors);
        Assert.NotEmpty(envelope.Errors);
    }

    private sealed class StubSystemStatusService(ICorrelationIdAccessor correlationIdAccessor) : ISystemStatusService
    {
        public Task<SystemStatusResponse> CheckReadinessAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new SystemStatusResponse(
                "PaperRebuild.Api", "0.1.0", "Testing", "healthy",
                correlationIdAccessor.CorrelationId, DateTimeOffset.UtcNow, []));
    }
}
