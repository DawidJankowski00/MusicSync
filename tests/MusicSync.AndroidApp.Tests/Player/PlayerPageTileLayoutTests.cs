using System.Xml.Linq;

namespace MusicSync.AndroidApp.Tests.Player;

/// <summary>
/// Układ kafelków 2×N w <c>PlayerPage.xaml</c> (MS-53): stała wysokość kafelka <c>56 dp</c>,
/// okładka <c>56×56</c> i nazwa wypełniająca wysokość z wyśrodkowaniem tekstu (<c>MaxLines=2</c>,
/// <c>TailTruncation</c>), żeby druga linia nie była ucinana przy pomiarze w <c>FlexLayout</c>.
/// </summary>
public sealed class PlayerPageTileLayoutTests
{
    private static readonly string PlayerPagePath =
        Path.Combine(AppContext.BaseDirectory, "PlayerPage.xaml");

    [Fact]
    public void Tiles_keep_fixed_56dp_height_and_allow_two_line_label_with_ellipsis()
    {
        Assert.True(File.Exists(PlayerPagePath), $"Brak {PlayerPagePath} — sprawdź CopyToOutputDirectory w csproj.");

        var doc = XDocument.Load(PlayerPagePath);
        var tilesFlex = doc.Descendants()
            .FirstOrDefault(e =>
                e.Name.LocalName == "FlexLayout"
                && e.Attribute("BindableLayout.ItemsSource")?.Value == "{Binding Tiles}");
        Assert.NotNull(tilesFlex);

        var tileBorder = tilesFlex!.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Border");
        Assert.NotNull(tileBorder);
        Assert.Equal("56", tileBorder!.Attribute("HeightRequest")?.Value);

        var cover = tileBorder.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "CoverView");
        Assert.NotNull(cover);
        Assert.Equal("56", cover!.Attribute("WidthRequest")?.Value);
        Assert.Equal("56", cover.Attribute("HeightRequest")?.Value);

        var titleLabel = tileBorder.Descendants()
            .FirstOrDefault(e =>
                e.Name.LocalName == "Label"
                && e.Attribute("Text")?.Value == "{Binding Name}");
        Assert.NotNull(titleLabel);
        Assert.Equal("Fill", titleLabel!.Attribute("VerticalOptions")?.Value);
        Assert.Equal("Center", titleLabel.Attribute("VerticalTextAlignment")?.Value);
        Assert.Equal("2", titleLabel.Attribute("MaxLines")?.Value);
        Assert.Equal("TailTruncation", titleLabel.Attribute("LineBreakMode")?.Value);
    }
}
