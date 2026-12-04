using ScormFactory.App;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class ProjectStructureTests
{
    private const string Json = """
        {"schemaVersion":"1.0","course":{"title":"Course","identifier":"course","language":"en"},
         "pages":[
           {"id":"first","templateId":"text-page","content":{"title":"Welcome"}},
           {"id":"second","templateId":"quiz","content":{"body":"Question"}},
           {"id":"third","templateId":"text-page","content":{"title":"   "}}
         ]}
        """;

    private static OpenProject Project(string? output = null) =>
        new("course.json", CourseParser.Parse(Json), Json, output);

    [Fact]
    public void PagesUseCourseOrderTitleFallbackAndHonestStatuses()
    {
        var structure = new ProjectStructure(Project());

        Assert.Equal("Course", structure.ProjectName);
        Assert.Equal("Course", structure.CourseTitle);
        Assert.Equal(new[] { "first", "second", "third" }, structure.Pages.Select(page => page.Id));
        Assert.Equal(new[] { 1, 2, 3 }, structure.Pages.Select(page => page.Number));
        Assert.Equal(new[] { "Welcome", "second", "third" }, structure.Pages.Select(page => page.Title));
        Assert.Equal(new[] { "text-page", "quiz", "text-page" }, structure.Pages.Select(page => page.TemplateId));
        Assert.All(structure.Pages, page =>
        {
            Assert.Equal("Not checked", page.ValidationStatus);
            Assert.Equal("Unavailable", page.MediaStatus);
        });
    }

    [Fact]
    public void ValidationStatusesCanBeUpdatedAndResetPerPage()
    {
        var structure = new ProjectStructure(Project());
        structure.SetPageValidationStatuses(new Dictionary<string, string>
        {
            ["first"] = "Valid",
            ["second"] = "Invalid"
        });

        Assert.Equal(new[] { "Valid", "Invalid", "Not checked" },
            structure.Pages.Select(page => page.ValidationStatus));

        structure.ResetPageValidationStatuses();
        Assert.All(structure.Pages, page => Assert.Equal("Not checked", page.ValidationStatus));
    }

    [Theory]
    [InlineData(" TEXT-PAGE ", "first,third")]
    [InlineData("SECOND", "second")]
    [InlineData("welcome", "first")]
    [InlineData("3", "third")]
    [InlineData("missing", "")]
    [InlineData(" ", "first,second,third")]
    public void SearchMatchesPageFieldsWithoutChangingOrder(string query, string expected)
    {
        var structure = new ProjectStructure(Project());
        Assert.Equal(expected, string.Join(",", structure.FilterPages(query).Select(page => page.Id)));
        Assert.Equal(3, structure.Pages.Count);
    }

    [Fact]
    public async Task SampleProjectNavigationReflectsOpenedProject()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Samples", "sample-course.json");
        var project = await new ProjectStore().OpenAsync(path);
        var structure = new ProjectStructure(project);

        Assert.Equal(project.Course.Pages.Select(page => page.Id), structure.Pages.Select(page => page.Id));
        Assert.Equal(new[] { "Welcome", "Summary" }, structure.Pages.Select(page => page.Title));
    }

    [Fact]
    public void SelectionAndProjectUpdateKeepOnlyValidCurrentPage()
    {
        var state = new WorkspaceState();
        state.SetProject(Project());
        state.SelectPage("second");
        state.UpdateProject(Project("/output"));

        Assert.Equal("second", state.SelectedPageId);
        Assert.Equal("/output", state.Structure!.OutputFolder);
        Assert.Throws<ArgumentException>(() => state.SelectPage("missing"));
        Assert.Equal("second", state.SelectedPageId);
        Assert.Throws<InvalidOperationException>(() => state.UpdateProject(Project() with { FilePath = "other.json" }));

        var updated = Project();
        state.UpdateProject(updated with { Course = updated.Course with { Pages = updated.Course.Pages.Where(page => page.Id != "second").ToArray() } });
        Assert.Null(state.SelectedPageId);

        state.SetProject(null);
        Assert.Null(state.SelectedPageId);
        Assert.Null(state.Structure);
        Assert.Throws<ArgumentException>(() => state.SelectPage("second"));
    }
}
