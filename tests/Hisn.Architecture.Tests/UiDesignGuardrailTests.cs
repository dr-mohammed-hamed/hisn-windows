using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using Xunit;

namespace Hisn.Architecture.Tests;

public sealed class UiDesignGuardrailTests
{
    [Fact]
    public void NavigationPages_MustNotContainHardcodedHexColors()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/Views"));
        Assert.True(Directory.Exists(viewsDir), $"Views directory not found: {viewsDir}");

        var pageFiles = Directory.GetFiles(viewsDir, "*Page.xaml", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(pageFiles);

        var hexColorPattern = new Regex(@"#[0-9A-Fa-f]{6,8}\b", RegexOptions.Compiled);

        foreach (var pageFile in pageFiles)
        {
            var content = File.ReadAllText(pageFile);
            var match = hexColorPattern.Match(content);
            Assert.False(
                match.Success,
                $"{Path.GetFileName(pageFile)} contains hardcoded hex color '{match.Value}'. Use WPF-UI theme brushes or StatusBadgeControl instead.");
        }
    }

    [Fact]
    public void NavigationPages_MustUseFluentPasswordBoxInsteadOfStandardWpfPasswordBox()
    {
        var viewsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Hisn.UI/Views"));
        Assert.True(Directory.Exists(viewsDir), $"Views directory not found: {viewsDir}");

        var pageFiles = Directory.GetFiles(viewsDir, "*Page.xaml", SearchOption.TopDirectoryOnly);
        Assert.NotEmpty(pageFiles);

        foreach (var pageFile in pageFiles)
        {
            var doc = new XmlDocument();
            doc.Load(pageFile);

            var nsmgr = new XmlNamespaceManager(doc.NameTable);
            nsmgr.AddNamespace("wpf", "http://schemas.microsoft.com/winfx/2006/xaml/presentation");

            var standardPasswordBoxes = doc.SelectNodes("//wpf:PasswordBox", nsmgr);
            Assert.True(
                standardPasswordBoxes is null || standardPasswordBoxes.Count == 0,
                $"{Path.GetFileName(pageFile)} must use <ui:PasswordBox> instead of standard WPF <PasswordBox>.");
        }
    }
}
