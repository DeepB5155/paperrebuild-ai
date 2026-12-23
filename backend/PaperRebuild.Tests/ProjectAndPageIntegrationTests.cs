using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using PaperRebuild.Application.Common;
using PaperRebuild.Application.DTOs;
using PaperRebuild.Domain.Enums;

namespace PaperRebuild.Tests;

public sealed class ProjectAndPageIntegrationTests : IAsyncLifetime
{
    private const string TestSigningKey = "integration-test-jwt-signing-key-with-at-least-64-characters-12345";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly PostgresTestDatabase _testDb = new();
    private WebApplicationFactory<Program> _factory = null!;

    public async Task InitializeAsync()
    {
        await _testDb.InitializeAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Default", _testDb.ConnectionString);
            builder.UseSetting("Jwt:Issuer", "PaperRebuild.Api");
            builder.UseSetting("Jwt:Audience", "PaperRebuild.Client");
            builder.UseSetting("Jwt:SigningKey", TestSigningKey);
            builder.UseSetting("RateLimiting:AuthPermitLimit", "100");
        });
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task SingleAndMultiPageProjectLifecycle_Filters_Reordering_And_Ownership()
    {
        using var clientA = _factory.CreateClient();
        using var clientB = _factory.CreateClient();

        var userA = await RegisterAndAuthenticateAsync(clientA, "projA@example.local");
        await RegisterAndAuthenticateAsync(clientB, "projB@example.local");

        // 1. Create Single-Page Project with A4 preset
        var singleResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Receipt Torn Single",
            Description: "One torn receipt",
            InputMode: InputMode.Combined,
            OutputMode: OutputMode.Original,
            PageMode: PageMode.Single,
            CutType: CutType.Irregular,
            ContentTypes: ["text", "tables"],
            DefaultPageSize: "A4",
            InitialPageCount: 1));
        Assert.Equal(HttpStatusCode.Created, singleResp.StatusCode);
        var singleProj = await singleResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions);
        Assert.NotNull(singleProj);
        Assert.Equal(1, singleProj.PageCount);
        Assert.Equal(2480, singleProj.DefaultPageWidth);
        Assert.Equal(3508, singleProj.DefaultPageHeight);

        // Reject adding a 2nd page to a Single-Page project
        var secondPageOnSingle = await clientA.PostAsJsonAsync($"/api/v1/projects/{singleProj.Id}/pages", new CreatePageRequest());
        Assert.Equal(HttpStatusCode.BadRequest, secondPageOnSingle.StatusCode);

        // 2. Create Multi-Page Project with Custom dimensions and 3 pages
        var multiResp = await clientA.PostAsJsonAsync("/api/v1/projects", new CreateProjectRequest(
            Name: "Multi Page Legal Binder",
            InputMode: InputMode.Mixed,
            OutputMode: OutputMode.Both,
            PageMode: PageMode.Multiple,
            CutType: CutType.Mixed,
            ContentTypes: ["text", "handwriting"],
            DefaultPageSize: "Custom",
            DefaultPageWidth: 1800,
            DefaultPageHeight: 2600,
            InitialPageCount: 3));
        Assert.Equal(HttpStatusCode.Created, multiResp.StatusCode);
        var multiProj = await multiResp.Content.ReadFromJsonAsync<ProjectDetailDto>(JsonOptions);
        Assert.NotNull(multiProj);
        Assert.Equal(3, multiProj.PageCount);

        // List & reorder pages on multi-page project
        var pages = await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{multiProj.Id}/pages", JsonOptions);
        Assert.NotNull(pages);
        Assert.Equal([1, 2, 3], pages.Select(p => p.PageNumber).ToArray());

        var reversedIds = pages.Select(p => p.Id).Reverse().ToList();
        var reorderResp = await clientA.PutAsJsonAsync($"/api/v1/projects/{multiProj.Id}/pages/reorder", new ReorderPagesRequest(reversedIds));
        Assert.Equal(HttpStatusCode.OK, reorderResp.StatusCode);
        var reordered = await reorderResp.Content.ReadFromJsonAsync<List<DocumentPageDto>>(JsonOptions);
        Assert.NotNull(reordered);
        Assert.Equal(reversedIds, reordered.Select(p => p.Id).ToList());
        Assert.Equal([1, 2, 3], reordered.Select(p => p.PageNumber).ToArray());

        // Reject invalid reorder containing a page from a different project
        var singlePages = await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{singleProj.Id}/pages", JsonOptions);
        var badReorderIds = new List<Guid> { reversedIds[0], reversedIds[1], singlePages![0].Id };
        var badReorder = await clientA.PutAsJsonAsync($"/api/v1/projects/{multiProj.Id}/pages/reorder", new ReorderPagesRequest(badReorderIds));
        Assert.Equal(HttpStatusCode.BadRequest, badReorder.StatusCode);

        // Update page preset and delete one page (renumbers cleanly)
        var patchPage = await clientA.PatchAsJsonAsync($"/api/v1/pages/{reordered[0].Id}", new UpdatePageRequest(PageSize: "Letter"));
        Assert.Equal(HttpStatusCode.OK, patchPage.StatusCode);
        var patchedPageDto = await patchPage.Content.ReadFromJsonAsync<DocumentPageDto>(JsonOptions);
        Assert.Equal(2550, patchedPageDto?.Width);

        var delPage = await clientA.DeleteAsync($"/api/v1/pages/{reordered[1].Id}");
        Assert.Equal(HttpStatusCode.NoContent, delPage.StatusCode);
        var afterDelPages = await clientA.GetFromJsonAsync<List<DocumentPageDto>>($"/api/v1/projects/{multiProj.Id}/pages", JsonOptions);
        Assert.Equal([1, 2], afterDelPages!.Select(p => p.PageNumber).ToArray());

        // 3. Search, pagination, archive, and summary stats
        var searchRes = await clientA.GetFromJsonAsync<PagedResult<ProjectDetailDto>>("/api/v1/projects?search=Binder&page=1&pageSize=10", JsonOptions);
        Assert.NotNull(searchRes);
        Assert.Single(searchRes.Items);
        Assert.Equal(multiProj.Id, searchRes.Items[0].Id);

        var archiveResp = await clientA.PostAsync($"/api/v1/projects/{singleProj.Id}/archive", null);
        Assert.Equal(HttpStatusCode.OK, archiveResp.StatusCode);

        var activeOnly = await clientA.GetFromJsonAsync<PagedResult<ProjectDetailDto>>("/api/v1/projects?includeArchived=false", JsonOptions);
        Assert.Single(activeOnly!.Items);

        var summary = await clientA.GetFromJsonAsync<ProjectSummaryStatsDto>("/api/v1/projects/summary");
        Assert.Equal(2, summary?.TotalProjects);
        Assert.Equal(1, summary?.ArchivedProjects);

        // 4. Cross-user ownership enforcement (User B cannot read, update, archive, add pages, or delete User A's project)
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/projects/{multiProj.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.DeleteAsync($"/api/v1/projects/{multiProj.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/v1/projects/{multiProj.Id}/pages")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PatchAsJsonAsync($"/api/v1/pages/{afterDelPages![0].Id}", new UpdatePageRequest(PageSize: "A3"))).StatusCode);

        // User B's list shows 0 projects
        var listB = await clientB.GetFromJsonAsync<PagedResult<ProjectDetailDto>>("/api/v1/projects", JsonOptions);
        Assert.Empty(listB!.Items);

        // 5. Delete project
        var deleteProj = await clientA.DeleteAsync($"/api/v1/projects/{singleProj.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteProj.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/projects/{singleProj.Id}")).StatusCode);
        Assert.Equal(userA.Id, multiProj.UserId);
    }

    private static async Task<UserDto> RegisterAndAuthenticateAsync(HttpClient client, string email)
    {
        var resp = await client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Password123", email));
        resp.EnsureSuccessStatusCode();
        var auth = await resp.Content.ReadFromJsonAsync<AuthResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
        return auth.User;
    }
}
