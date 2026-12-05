using ScormFactory.App;
using ScormFactory.Core;
using Xunit;

namespace ScormFactory.Core.Tests;

public sealed class IdeWorkspaceStateTests
{
    [Fact]
    public void SwitchingWorkspacesPreservesIndependentOpenDocumentsAndUnsavedChanges()
    {
        var state = new IdeWorkspaceState();
        var template = new TextDocumentSession("page.sbn", "{{ title }}", TextDocumentLanguage.Scriban);
        var component = new TextDocumentSession("button.css", ".button {}", TextDocumentLanguage.Css);
        state.TemplateDocuments.Open(template);
        state.ComponentDocuments.Open(component);
        template.RecordEdit(template.Text, "{{ heading }}");
        template.Text = "{{ heading }}";
        component.RecordEdit(component.Text, ".button { color: red; }");
        component.Text = ".button { color: red; }";

        state.SwitchTo(IdeWorkspace.Template);
        Assert.Same(state.TemplateDocuments, state.ActiveDocumentWorkspace);
        Assert.Same(template, state.TemplateDocuments.ActiveDocument);
        state.SwitchTo(IdeWorkspace.Component);
        Assert.Same(component, state.ComponentDocuments.ActiveDocument);
        state.SwitchTo(IdeWorkspace.Template);

        Assert.True(state.TemplateDocuments.HasUnsavedChanges);
        Assert.True(state.ComponentDocuments.HasUnsavedChanges);
        Assert.Equal("{{ heading }}", state.TemplateDocuments.ActiveDocument!.Text);
        Assert.Equal(".button { color: red; }", state.ComponentDocuments.ActiveDocument!.Text);
    }
}
