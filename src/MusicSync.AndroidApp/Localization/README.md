# Texts of the phone app (English and Polish)

The app shows English by default and Polish on a Polish system (`AppCulture`, applied at the start of
`MauiProgram.CreateMauiApp`). Every text the user sees comes from a resource file; no user text is
written as a literal in code or XAML.

## Files

| File | Language |
| :--- | :--- |
| `Resources/Strings/<Area>.resx` | English, the neutral (default) language |
| `Resources/Strings/<Area>.pl.resx` | Polish |

One area per part of the app: `Common` (tab titles, shared buttons), `Settings`, `SettingsUpdate`;
later tasks add `Sync…` (adding playlists, downloads, notifications) and `Player…` (player, Android Auto).
A new `<Area>.resx` needs no project change: `Localization/Strings.targets` generates a public class
`MusicSync.AndroidApp.Resources.Strings.<Area>` with one static property per key, in the app and in the
test project.

Keys are English, PascalCase, and say what the text is for (`ScanQr`, `DiscoveryNothingFound`).
Keep the same order of keys in both files.

## Using a text

XAML:

```xml
xmlns:strings="clr-namespace:MusicSync.AndroidApp.Resources.Strings"
...
<Button Text="{x:Static strings:Settings.ScanQr}" />
```

C#:

```csharp
using MusicSync.AndroidApp.Localization;
using MusicSync.AndroidApp.Resources.Strings;

StatusMessage = Settings.Saved;
StatusMessage = Text.Format(Settings.DiscoveryFoundMany, servers.Count); // "Computers found: {0}. …"
```

A message that used to be a `public const string` becomes `public static string X => Area.Key;`, so it
follows the language (constants cannot). Exception texts and log messages are not translated: they are
written in English directly.

## Tests

- Every test runs with English texts (`tests/…/Localization/TestCulture.cs`), whatever the language of
  the machine. Use `using var language = new UiCultureScope("pl-PL");` to check a Polish text.
- `ResourceCompletenessTests` checks every area: each English key has a Polish text with the same
  `{0}` placeholders, nothing is empty, and no Polish is left in the English file.
- `NoHardcodedTextTests` lists the files already moved to resources and fails when Polish text appears
  in them outside comments. Add a file to the list when its texts move to resources.
