using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using NUnit.Framework;

namespace GitExtensions.ParityInventory.Tests;

// parity-scaffolding: Exercises evidence acceptance and the limited ledger update.
[TestFixture]
public sealed class CompositionEvidenceTests
{
    private const string Family = "Button and icon button";
    private const string FixtureHead = "0123456789abcdef0123456789abcdef01234567";
    private const string FamilyPath = "families.json";

    [Test]
    public void Multiple_types_must_have_the_same_measured_consumer()
    {
        Dictionary<string, string[]> routes = new()
        {
            ["A"] = ["one", "two"],
            ["B"] = ["two", "three"],
            ["C"] = ["three"],
        };
        CompositionRunner.CommonConsumers(["A", "B"], type => routes[type]).Should().Equal("two");
        CompositionRunner.CommonConsumers(["A", "B", "C"], type => routes[type]).Should().BeEmpty();
    }

    [Test]
    public void Only_an_empty_marker_with_its_own_abstract_declaration_can_use_measured_subclasses()
    {
        const string marker = "<UserControl xmlns='https://github.com/avaloniaui' />";
        Dictionary<string, string> files = new()
        {
            ["Page.axaml"] = marker,
            ["Page.axaml.cs"] = "namespace UI; public abstract partial class Page { }",
        };
        string? Resolve() => CompositionRunner.AbstractViewOwner("Page.axaml", files, ["UI.Page"]);

        Resolve().Should().Be("UI.Page");
        files["Page.axaml"] = marker.Replace("/>", "><Button /></UserControl>");
        Resolve().Should().BeNull();
        files["Page.axaml"] = marker.Replace("/>", "Background='Red' />");
        Resolve().Should().BeNull();
        files["Page.axaml"] = marker;
        files["Page.axaml.cs"] = "namespace Other; public abstract partial class Page { }";
        Resolve().Should().BeNull();
        files["Page.axaml.cs"] = "namespace UI; public partial class Page { }";
        Resolve().Should().BeNull();
    }

    [Test]
    public void An_absorbed_control_must_match_the_complete_inventoried_host()
    {
        Dictionary<string, string> files = new()
        {
            ["Dialog.axaml"] = "<Window xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' x:Class='UI.Dialog' />",
            ["Dialog.axaml.cs"] = "namespace UI; public partial class Dialog { }",
        };
        Dictionary<string, (string[] Original, string[] Twin)> parts = new()
        {
            ["UI.Dialog"] = ([], ["Dialog.axaml", "Dialog.axaml.cs"]),
        };

        CompositionRunner.HasCompleteHost(files, parts).Should().BeTrue();
        parts["UI.Dialog"] = ([], ["Dialog.axaml", "Dialog.axaml.cs", "Dialog.Events.cs"]);
        CompositionRunner.HasCompleteHost(files, parts).Should().BeFalse();
        parts.Clear();
        CompositionRunner.HasCompleteHost(files, parts).Should().BeFalse();
    }

    [TestCase("", "Source.cs", "Link.cs", true)]
    [TestCase("", "Other.cs", "Link.cs", false)]
    [TestCase("", "Source.cs", "Other.cs", false)]
    [TestCase("Condition='false'", "Source.cs", "Link.cs", false)]
    [TestCase("Exclude='**/*'", "Source.cs", "Link.cs", false)]
    public void Compile_link_should_identify_the_same_physical_and_logical_files(string attributes, string file, string link, bool expected)
    {
        using TemporaryDirectory temporary = new();
        string project = Directory.CreateDirectory(Path.Combine(temporary.Path, "Project")).FullName;
        File.WriteAllText(Path.Combine(temporary.Path, "Source.cs"), "class Source { }");
        File.WriteAllText(Path.Combine(project, "Project.csproj"), $"""
            <Project>
              <ItemGroup>
                <Compile Include="..\{file}" Link="Folder\{link}" {attributes} />
              </ItemGroup>
            </Project>
            """);
        CompositionRunner.HasCompileLink(temporary.Path, "Source.cs", "Project/Folder/Link.cs").Should().Be(expected);
        CompositionRunner.HasCompileLink(temporary.Path, "Absent.cs", "Project/Folder/Link.cs").Should().BeFalse();
    }

    [TestCase("unchanged")]
    [TestCase("changed source")]
    [TestCase("changed twin")]
    [TestCase("different mapping")]
    [TestCase("analyzed")]
    [TestCase("finding")]
    [TestCase("unused")]
    [TestCase("duplicate")]
    [TestCase("missing rationale")]
    public void Mapping_reviews_should_pin_unsupported_declarations_without_waiving_findings(string change)
    {
        using TemporaryDirectory temporary = new();
        string source = Path.Combine(temporary.Path, "Source.cs");
        string twin = Path.Combine(temporary.Path, "Twin.cs");
        File.WriteAllText(source, "record Source(int X);\r\n");
        File.WriteAllText(twin, "record Source(double X);\n");
        string path = Path.Combine(temporary.Path, "review.json");
        JsonObject review = new()
        {
            ["source"] = source,
            ["twin"] = twin,
            ["sourceSha256"] = Convert.ToHexString(SHA256.HashData("record Source(int X);\n"u8)),
            ["twinSha256"] = Convert.ToHexString(SHA256.HashData("record Source(double X);\n"u8)),
            ["rationale"] = change == "missing rationale" ? "" : "Coordinates use DIPs.",
        };
        JsonArray entries = [review];
        if (change == "duplicate")
        {
            entries.Add(review.DeepClone());
        }

        JsonObject document = new() { ["schemaVersion"] = 4, ["mappingReviews"] = entries, ["deviations"] = new JsonArray() };
        File.WriteAllText(path, document.ToJsonString());
        if (change == "changed source" || change == "changed twin")
        {
            File.AppendAllText(change == "changed source" ? source : twin, " ");
        }

        List<SweepMappingResult> mappings = change == "unused" ? [] :
        [
            new()
            {
                Source = source,
                Twin = change == "different mapping" ? source : twin,
                PortMapStatus = "functional",
                AnalysisStatus = change == "analyzed" ? "analyzed" : "unsupported",
                TypeNames = [],
                FindingCount = change == "finding" ? 1 : 0,
                DependentFindingCount = 0,
                TotalDifferenceCount = change == "finding" ? 1 : 0,
                Evidence = [],
                Note = "Unsupported shape.",
            },
        ];
        Action validate = () => ReviewedFrameworkDeviationManifest.Read(path).ValidateMappingReviews(mappings);
        if (change != "unchanged")
        {
            validate.Should().Throw<InvalidDataException>();
            return;
        }

        validate();
        mappings.Single().AnalysisStatus.Should().Be("unsupported");
        mappings.Single().Note.Should().Be("Unsupported shape. Structural adaptation reviewed. Coordinates use DIPs.");
    }

    [TestCase("complete", true)]
    [TestCase("missing state", false)]
    [TestCase("wrong backend", false)]
    [TestCase("wrong checkout", false)]
    [TestCase("duplicate cell", false)]
    [TestCase("changed styles", false)]
    [TestCase("changed capture", false)]
    public void Read_should_require_every_verified_native_cell(string difference, bool expected)
    {
        using TemporaryDirectory temporary = new();
        string root = temporary.Path;
        JsonObject input = WriteEntry("styles.axaml", "shared styles");
        WriteEntry("same-repository.json", new JsonObject { ["head"] = FixtureHead }.ToJsonString());
        WriteEntry("theme-review.json", "review of all source and twin themes");
        JsonArray cells = [];
        foreach (string state in new[] { "pressed", "disabled" })
        {
            foreach (string theme in new[] { "light", "dark", "custom" })
            {
                foreach (int scale in new[] { 100, 125, 150 })
                {
                    string name = $"{state}-{theme}-{scale}";
                    JsonObject original = WriteEntry($"{name}-source.png", $"source frame {name}");
                    JsonObject twin = WriteEntry($"{name}-twin.png", $"twin frame {name}");
                    original["repositoryHead"] = FixtureHead;
                    twin["repositoryHead"] = FixtureHead;
                    cells.Add(new JsonObject
                    {
                        ["state"] = state,
                        ["theme"] = theme,
                        ["scale"] = scale,
                        ["winforms"] = original,
                        ["avalonia"] = twin,
                        ["result"] = "passed",
                        ["acquisition"] = "nativeMonitor",
                    });
                }
            }
        }

        JsonObject first = cells[0]!.AsObject();
        switch (difference)
        {
            case "missing state":
                cells.RemoveAt(0);
                break;
            case "wrong backend":
                first["acquisition"] = "headless";
                break;
            case "wrong checkout":
                first["avalonia"]!["repositoryHead"] = new string('0', 40);
                break;
            case "duplicate cell":
                cells[1] = first.DeepClone();
                break;
            case "changed styles":
                WriteEntry("styles.axaml", "changed styles");
                break;
            case "changed capture":
                WriteEntry(first["avalonia"]!["path"]!.GetValue<string>(), "replacement frame");
                break;
        }

        JsonObject manifest = new()
        {
            ["schemaVersion"] = 1,
            ["families"] = new JsonArray(new JsonObject
            {
                ["name"] = Family,
                ["controls"] = new JsonArray(new JsonObject { ["type"] = "Button" }),
                ["requiredStates"] = new JsonArray("pressed", "disabled"),
                ["review"] = new JsonObject
                {
                    ["inputs"] = new JsonArray(input),
                    ["repositoryFixture"] = "same-repository.json",
                    ["themeEvidence"] = "theme-review.json",
                    ["cells"] = cells,
                },
            }),
        };
        WriteEntry(FamilyPath, manifest.ToJsonString());

        CompositionProofs proofs = CompositionEvidence.Read(root, FamilyPath, platformReceipt: null);

        proofs.Controls["Button"].Family.Should().Be(Family);
        proofs.VerifiedFamilies.Contains(Family).Should().Be(expected);
        proofs.PlatformEvidence.Should().BeEmpty();

        WriteEntry("View.axaml", """<Button xmlns="https://github.com/avaloniaui" />""");
        WriteEntry("inventory.json", """
            {
              "analyzedCommit": "0123456789abcdef0123456789abcdef01234567",
              "types": [],
              "mappings": [
                {"source":"View.cs","twin":"View.axaml","typeNames":[],"analysisStatus":"analyzed"}
              ]
            }
            """);
        const string ledgerPath = "ledger.json";
        WriteEntry(ledgerPath, """
            {
              "components": [
                {
                  "source": "View.cs",
                  "twin": "View.axaml",
                  "complete": false,
                  "axes": {
                    "structural": {"status":"verified","note":"Reviewed members"},
                    "functional": {"status":"partial","note":"One input path"},
                    "visual": {"status":"gap","note":"The local layout still needs review"},
                    "behavioralState": {"status":"unverified","note":""},
                    "themingAndColor": {"status":"unverified","note":""},
                    "platform": {"status":"unverified","note":""}
                  }
                }
              ]
            }
            """);
        CompositionResult result = CompositionRunner.Run(root, ledgerPath, "inventory.json", FamilyPath,
            platformReceipt: null, "decisions.json", apply: true);
        JsonObject axes = CompositionEvidence.Load(root, ledgerPath)["components"]![0]!["axes"]!.AsObject();
        result.Components.Should().ContainSingle();
        result.Components[0].Credits.Should().BeEmpty("verified family matrices alone cannot prove the view");
        result.Components[0].StateIssues.Should().Contain("Missing state audit.");
        result.Components[0].ThemeIssues.Should().Contain("Missing theme audit.");
        CompositionEvidence.ReadString(axes["structural"]!.AsObject(), "status").Should().Be("verified");
        CompositionEvidence.ReadString(axes["functional"]!.AsObject(), "status").Should().Be("partial");
        CompositionEvidence.ReadString(axes["visual"]!.AsObject(), "status").Should().Be("gap");
        CompositionEvidence.ReadString(axes["platform"]!.AsObject(), "status").Should().Be("unverified");
        CompositionEvidence.ReadString(axes["behavioralState"]!.AsObject(), "status").Should().Be("unverified");
        CompositionEvidence.ReadString(axes["themingAndColor"]!.AsObject(), "status").Should().Be("unverified");
        string after = File.ReadAllText(Path.Combine(root, ledgerPath));
        CompositionRunner.Run(root, ledgerPath, "inventory.json", FamilyPath, platformReceipt: null, "decisions.json", apply: true);
        File.ReadAllText(Path.Combine(root, ledgerPath)).Should().Be(after);

        if (expected)
        {
            WriteEntry("View.axaml.cs", "class View { bool NativeMode => OperatingSystem.IsWindows(); }");
            CompositionResult changed = CompositionRunner.Run(root, ledgerPath, "inventory.json", FamilyPath,
                platformReceipt: null, "decisions.json", apply: true);
            changed.Components[0].Credits.Should().BeEmpty();
            changed.Components[0].PlatformIssues.Should().ContainSingle().Which.Should().Contain("OperatingSystem");
            JsonObject changedAxes = CompositionEvidence.Load(root, ledgerPath)["components"]![0]!["axes"]!.AsObject();
            CompositionEvidence.ReadString(changedAxes["behavioralState"]!.AsObject(), "status").Should().Be("unverified");
            CompositionEvidence.ReadString(changedAxes["themingAndColor"]!.AsObject(), "status").Should().Be("unverified");

            WriteEntry("View.axaml", """<Button xmlns="https://github.com/avaloniaui" Background="Red" />""");
            CompositionRunner.Run(root, ledgerPath, "inventory.json", FamilyPath, platformReceipt: null, "decisions.json", apply: true);
            JsonObject overriddenAxes = CompositionEvidence.Load(root, ledgerPath)["components"]![0]!["axes"]!.AsObject();
            CompositionEvidence.ReadString(overriddenAxes["behavioralState"]!.AsObject(), "status").Should().Be("unverified");
            CompositionEvidence.ReadString(overriddenAxes["themingAndColor"]!.AsObject(), "status").Should().Be("unverified");
        }

        JsonObject WriteEntry(string path, string contents)
        {
            string resolved = Path.Combine(root, path);
            File.WriteAllText(resolved, contents);
            return new JsonObject
            {
                ["path"] = path,
                ["sha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(resolved))),
            };
        }
    }

    [TestCase("<Window/>", false, true)]
    [TestCase("<GitModuleForm/>", false, true)]
    [TestCase("<GitExtensionsFormBase/>", false, true)]
    [TestCase("<GitExtensionsForm/>", false, true)]
    [TestCase("<UserControl/>", true, true)]
    [TestCase("<UserControl/>", false, false)]
    public void Native_review_should_cover_windows_and_custom_drawing(string markup, bool paints, bool expected)
        => NativePairReview.Required(markup, paints).Should().Be(expected);

    [Test]
    public void Custom_drawing_should_be_visible_in_both_reviewed_pairs()
    {
        JsonArray pairs = [new JsonObject { ["drawings"] = new JsonArray("A.cs", "B.cs") }];
        JsonObject review = new() { ["pairs"] = pairs };
        NativePairReview.ReviewedDrawings(review).Should().BeEmpty();
        JsonObject second = new();
        pairs.Add(second);
        NativePairReview.ReviewedDrawings(review).Should().BeEmpty();
        second["drawings"] = new JsonArray("B.cs", "a.cs");
        NativePairReview.ReviewedDrawings(review).Should().Equal("B.cs");

        JsonObject toolbar = new() { ["drawings"] = new JsonArray("C.cs") };
        JsonArray extra = [new JsonObject { ["drawings"] = new JsonArray("A.cs", "C.cs") }, toolbar];
        review["drawingReviews"] = new JsonArray(new JsonObject { ["pairs"] = extra });
        NativePairReview.ReviewedDrawings(review).Should().Equal("B.cs", "C.cs");
    }

    [TestCase("reviewed", true)]
    [TestCase("reused drawing", false)]
    [TestCase("missing drawing", false)]
    [TestCase("missing pair", false)]
    [TestCase("same capture", false)]
    [TestCase("changed capture", false)]
    [TestCase("different checkout", false)]
    [TestCase("wrong scale", false)]
    [TestCase("no observation", false)]
    [TestCase("wrong color", false)]
    [TestCase("layout", true)]
    [TestCase("color", false)]
    [TestCase("both", false)]
    [TestCase("wrong dpi", false)]
    [TestCase("wrong app", false)]
    [TestCase("empty file", false)]
    [TestCase("missing dimensions", false)]
    public void Native_review_should_require_two_reviewed_pairs(string difference, bool expected)
    {
        using TemporaryDirectory temporary = new();
        JsonArray pairs = [];
        foreach ((string theme, int scale) in new[] { ("light", 100), ("dark", 150) })
        {
            pairs.Add(new JsonObject
            {
                ["theme"] = theme,
                ["scale"] = scale,
                ["acquisition"] = "nativeMonitor",
                ["observation"] = "Aligned and legible.",
                ["result"] = "passed",
                ["winforms"] = Frame(theme, scale, "WinForms"),
                ["avalonia"] = Frame(theme, scale, "Avalonia"),
            });
        }

        JsonObject dark = pairs[1]!.AsObject();
        switch (difference)
        {
            case "missing pair":
                pairs.RemoveAt(1);
                break;
            case "same capture":
                dark["avalonia"] = dark["winforms"]!.DeepClone();
                break;
            case "changed capture":
                File.AppendAllText(Path.Combine(temporary.Path, "dark/WinForms/dialog.png"), "modified");
                break;
            case "different checkout":
                dark["winforms"]!["repositoryHead"] = "other";
                break;
            case "wrong scale":
                dark["scale"] = 100;
                break;
            case "no observation":
                dark["observation"] = "";
                break;
            case "layout":
            case "color":
            case "both":
                dark["result"] = "failed";
                dark["findings"] = difference == "both" ? new JsonArray("layout", "color") : new JsonArray(difference);
                break;
            case "wrong color":
                dark["result"] = "failed";
                break;
        }

        JsonObject review = new() { ["pairs"] = pairs };
        if (difference is "reused drawing" or "missing drawing")
        {
            JsonArray captures = difference == "reused drawing" ? pairs.DeepClone().AsArray() : [];
            review["drawingReviews"] = new JsonArray(new JsonObject { ["pairs"] = captures });
        }

        bool valid = NativePairReview.Validate(temporary.Path, FixtureHead, review).Length == 0;
        valid.Should().Be(expected);
        if (difference is "layout" or "color" or "both")
        {
            NativePairReview.Findings(review, "layout").Any().Should().Be(difference != "color");
        }

        return;

        JsonObject Frame(string theme, int scale, string app)
        {
            string name = $"{theme}/{app}/dialog.png";
            string path = Path.Combine(temporary.Path, name);
            string directory = Directory.CreateDirectory(Path.GetDirectoryName(path)!).FullName;
            bool change = app == "Avalonia" && theme == "dark";
            int dpi = scale * 96 / 100;
            File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(new
            {
                app = change && difference == "wrong app" ? "WinForms" : app,
                head = FixtureHead,
                theme,
                dpi,
            }));
            if (!change || difference != "missing dimensions")
            {
                File.WriteAllText(Path.Combine(directory, "dialog-dimensions.json"), JsonSerializer.Serialize(new
                {
                    width = 1,
                    height = 1,
                    dpi = change && difference == "wrong dpi" ? 96 : dpi,
                    provenance = "GetDpiForWindow",
                }));
            }

            const string Pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
            File.WriteAllBytes(path, change && difference == "empty file" ? [] : Convert.FromBase64String(Pixel));
            return new JsonObject
            {
                ["repositoryHead"] = FixtureHead,
                ["path"] = name,
                ["sha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
            };
        }
    }

    [TestCase("complete", true)]
    [TestCase("changed sources", false)]
    [TestCase("untracked sources", false)]
    [TestCase("partial receipt", false)]
    [TestCase("failed Linux", false)]
    [TestCase("wrong backend", false)]
    [TestCase("unconfined Flatpak", false)]
    public void Platform_credit_should_require_a_current_full_gate_and_each_runtime(string difference, bool expected)
    {
        using TemporaryDirectory temporary = new();
        string root = temporary.Path;
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "src/Pure.cs"), "class Pure { }");
        temporary.Git("init", "--quiet");
        temporary.Git("add", "src/Pure.cs");
        string tree = temporary.Git("write-tree");
        Write(FamilyPath, new JsonObject { ["schemaVersion"] = 1, ["families"] = new JsonArray() });
        const string receipt = "verification/run/receipt.json";
        JsonArray legs =
        [
            new JsonObject
            {
                ["name"] = "linux",
                ["status"] = difference == "failed Linux" ? "failed" : "passed",
                ["filter"] = "Category!=VisualParityCapture",
                ["passed"] = 12,
                ["failed"] = 0,
            },
            new JsonObject { ["name"] = "windows-smoke", ["status"] = "passed" },
            new JsonObject { ["name"] = "linux-runtime", ["status"] = "passed" },
            new JsonObject { ["name"] = "flatpak", ["status"] = "passed" },
        ];
        Write(receipt, new JsonObject
        {
            ["level"] = "Exit",
            ["status"] = "passed",
            ["partial"] = difference == "partial receipt",
            ["tree"] = tree,
            ["legs"] = legs,
        });
        Write("verification/run/windows-smoke/smoke.json", new JsonObject { ["platform"] = "windows" });
        Write("verification/run/linux-runtime/x11/smoke.json", new JsonObject { ["backend"] = "x11" });
        Write("verification/run/linux-runtime/wayland/smoke.json", new JsonObject
        {
            ["backend"] = difference == "wrong backend" ? "x11" : "wayland",
        });
        Write("verification/run/flatpak-smoke/flatpak/smoke.json", new JsonObject
        {
            ["backend"] = "wayland",
            ["x11Fallback"] = "passed",
            ["confined"] = difference != "unconfined Flatpak",
        });
        if (difference == "changed sources")
        {
            File.AppendAllText(Path.Combine(root, "src/Pure.cs"), "\nclass NewType { }");
        }
        else if (difference == "untracked sources")
        {
            File.WriteAllText(Path.Combine(root, "src/Untracked.cs"), "class Untracked { }");
        }

        if (expected)
        {
            CompositionProofs proofs = CompositionEvidence.Read(root, FamilyPath, receipt);
            proofs.PlatformEvidence.Should().Equal(receipt, "verification/run/windows-smoke/smoke.json",
                "verification/run/linux-runtime/x11/smoke.json", "verification/run/linux-runtime/wayland/smoke.json",
                "verification/run/flatpak-smoke/flatpak/smoke.json");

            File.WriteAllText(Path.Combine(root, "View.axaml"),
                """<Button xmlns="https://github.com/avaloniaui" Background="Red" />""");
            Write("inventory.json", new JsonObject
            {
                ["analyzedCommit"] = FixtureHead,
                ["types"] = new JsonArray(),
                ["mappings"] = new JsonArray(new JsonObject
                {
                    ["source"] = "View.cs",
                    ["twin"] = "View.axaml",
                    ["typeNames"] = new JsonArray(),
                    ["analysisStatus"] = "analyzed",
                }),
            });
            Write("ledger.json", JsonNode.Parse("""
                {
                  "components": [{
                    "source": "View.cs",
                    "twin": "View.axaml",
                    "complete": false,
                    "axes": {
                      "structural": { "status": "unverified", "note": "" },
                      "functional": { "status": "unverified", "note": "" },
                      "visual": { "status": "unverified", "note": "" },
                      "behavioralState": { "status": "unverified", "note": "" },
                      "themingAndColor": { "status": "unverified", "note": "" },
                      "platform": { "status": "unverified", "note": "" }
                    }
                  }]
                }
                """)!.AsObject());
            CompositionResult result = CompositionRunner.Run(root, "ledger.json", "inventory.json", FamilyPath, receipt, "decisions.json", apply: true);
            result.Components.Should().ContainSingle().Which.Credits.Should().Equal("platform");

            File.WriteAllText(Path.Combine(root, "View.axaml.cs"), "class View { bool IsNative => OperatingSystem.IsWindows(); }");
            CompositionRunner.Run(root, "ledger.json", "inventory.json", FamilyPath, receipt, "decisions.json", apply: true);
            JsonObject axes = CompositionEvidence.Load(root, "ledger.json")["components"]![0]!["axes"]!.AsObject();
            CompositionEvidence.ReadString(axes["platform"]!.AsObject(), "status").Should().Be("partial");
        }
        else
        {
            Action read = () => CompositionEvidence.Read(root, FamilyPath, receipt);
            read.Should().Throw<InvalidDataException>();
        }

        void Write(string path, JsonObject content)
        {
            string destination = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllText(destination, content.ToJsonString());
        }
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void Update_should_keep_uncredited_sections_and_unmodified_rows_byte_identical(string lineEnding)
    {
        string original = """
            {
              "metadata": "keep",
              "components": [
                {
                  "source": "first.cs",
                  "complete": false,
                  "axes": {
                    "functional": {"status":"verified","platforms":["windows"]},
                    "visual": {"status":"partial"},
                    "platform": {"status":"unverified"}
                  }
                },
                {
                  "source": "second.cs",
                  "complete": false,
                  "axes": {"platform": {"status":"unverified"}}
                }
              ]
            }
            """.ReplaceLineEndings(lineEnding);
        JsonArray components = JsonNode.Parse(original)!["components"]!.AsArray();
        JsonSerializerOptions options = new() { WriteIndented = true, NewLine = lineEnding == "\n" ? "\r\n" : "\n" };
        CompositionLedgerFile.Update(original, components, ["platform"], options).Should().Be(original);
        components[0]!["axes"]!["platform"]!["status"] = "verified";

        string updated = CompositionLedgerFile.Update(original, components, ["platform"], options);

        updated.ReplaceLineEndings(lineEnding).Should().Be(updated);
        updated.Should().Contain(""" "functional": {"status":"verified","platforms":["windows"]} """.Trim());
        updated.Should().Contain(""" "visual": {"status":"partial"} """.Trim());
        updated.Should().Contain(""" "axes": {"platform": {"status":"unverified"}} """.Trim());
        JsonNode.Parse(updated)!["components"]![0]!["axes"]!["platform"]!["status"]!.GetValue<string>().Should().Be("verified");
        CompositionLedgerFile.Update(updated, components, ["platform"], options).Should().Be(updated);
    }

    [Test]
    public void View_checks_should_require_both_platforms_and_assess_the_two_axes_independently()
    {
        using TemporaryDirectory temporary = new();
        string root = temporary.Path;
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "src/View.axaml"), "<UserControl/>");
        temporary.Git("init", "--quiet");
        temporary.Git("add", "src/View.axaml");
        string tree = temporary.Git("write-tree");
        File.WriteAllText(Path.Combine(root, FamilyPath), """{"schemaVersion":1,"families":[]}""");
        File.WriteAllText(Path.Combine(root, "inventory.json"), """
            {
              "analyzedCommit": "0123456789abcdef0123456789abcdef01234567",
              "types": [],
              "mappings": [{"source":"View.cs","twin":"src/View.axaml","typeNames":[],"analysisStatus":"analyzed"}]
            }
            """);
        string ledger = Path.Combine(root, "ledger.json");
        File.WriteAllText(ledger, """
            {
              "components": [
                {
                  "source":"View.cs",
                  "twin":"src/View.axaml",
                  "complete":false,
                  "axes":{
                    "structural":{"status":"verified","note":""},
                    "functional":{"status":"partial","note":"Open command"},
                    "visual":{"status":"gap","note":"Layout"},
                    "behavioralState":{"status":"unverified","note":"the complete interaction state matrix has not been exercised Retain prior observations."},
                    "themingAndColor":{"status":"unverified","note":""},
                    "platform":{"status":"verified","note":"Verified by composition from existing runtime checks."}
                  }
                }
              ]
            }
            """);
        Directory.CreateDirectory(Path.Combine(root, "checks"));
        string windows = Path.Combine(root, "checks/focused.trx");
        string linux = Path.Combine(root, "checks/linux-focused.trx");
        WriteReceipt(tree);
        File.WriteAllText(windows, Results());
        File.WriteAllText(linux, Results());
        Run().Credits.Should().BeEquivalentTo("behavioralState", "themingAndColor");
        string measured = File.ReadAllText(ledger);
        measured.Should().NotContain(LedgerRunner.UnmeasuredState).And.Contain("Retain prior observations.");
        measured.Should().Contain("checks/linux-focused.trx").And.Contain("checks/receipt.json").And.Contain("report.json");
        Run().Credits.Should().BeEmpty();
        File.ReadAllText(ledger).Should().Be(measured);
        Status("platform").Should().Be("verified");

        CompositionViewEvidence views = new(root, "checks/receipt.json");
        views.Consumers("Button").Should().Equal("src/View.axaml");
        views.Consumers("GitUI.Binding").Should().Equal("src/View.axaml");
        views.Consumers("OtherButton").Should().BeEmpty();
        File.WriteAllText(linux, Results(controls: 2));
        new CompositionViewEvidence(root, "checks/receipt.json").Consumers("Button").Should().BeEmpty();
        new CompositionViewEvidence(root, "checks/receipt.json").Consumers("GitUI.Binding").Should().BeEmpty();
        Run().StateIssues.Should().ContainSingle().Which.Should().Contain("unmeasured controls");
        File.WriteAllText(linux, Results(controls: 0));
        Run().StateIssues.Should().ContainSingle().Which.Should().Contain("linux state");
        Status("behavioralState").Should().Be("partial");
        Status("themingAndColor").Should().Be("verified");
        File.WriteAllText(linux, Results());
        File.WriteAllText(windows, Results(custom: false));
        CompositionRow missing = Run();
        missing.ThemeIssues.Should().ContainSingle().Which.Should().Contain("windows custom");
        missing.Credits.Should().Equal("behavioralState");
        Status("themingAndColor").Should().Be("partial");

        File.WriteAllText(windows, Results());
        File.WriteAllText(Path.Combine(root, "src/View.axaml"), """<UserControl Background="Red"/>""");
        Action stale = () => Run();
        stale.Should().Throw<InvalidDataException>();
        UpdateReceipt();
        Run().ThemeIssues.Should().ContainSingle().Which.Should().Contain("untraced paint");
        Status("themingAndColor").Should().Be("partial");

        File.WriteAllText(Path.Combine(root, "src/View.axaml"), "<Window/>");
        UpdateReceipt();
        CompositionRow window = Run();
        window.RequiresNativeReview.Should().BeTrue();
        window.StateIssues.Should().BeEmpty();
        window.ThemeIssues.Should().ContainSingle().Which.Should().Contain("native review");
        Status("behavioralState").Should().Be("verified");
        Status("platform").Should().Be("verified");
        Status("functional").Should().Be("partial");
        Status("visual").Should().Be("gap");
        File.WriteAllText(linux, Results().Replace("outcome=\"Passed\"", "outcome=\"NotExecuted\""));
        Action skipped = () => Run();
        skipped.Should().Throw<InvalidDataException>();

        static string Results(int controls = 1, bool custom = true)
        {
            string themes = string.Join("\n", (custom ? new[] { "light", "dark", "custom" } : ["light", "dark"]).Select(
                theme => "theme-audit " + JsonSerializer.Serialize(new
                {
                    Path = "src/View.axaml",
                    Theme = theme,
                    Checked = 4,
                    Frame = "passed",
                    Passed = true,
                    Issues = Array.Empty<string>(),
                })));
            return $$"""
                <TestRun><Results>
                <UnitTestResult testName="Theme_audit_should_measure_each_view_in_three_themes" outcome="Passed">
                  <Output><StdOut>{{themes}}</StdOut></Output>
                </UnitTestResult>
                <UnitTestResult testName="State_audit_should_measure_the_realized_controls_in_each_view" outcome="Passed">
                  <Output><StdOut>state-audit {"Path":"src/View.axaml","Frame":"passed","Controls":{{controls}},"Checked":1,"Owners":["GitUI.Binding"],"Checks":["1 Button#save disabled GitExtensionsDisabledForegroundBrush Gray"],"Issues":[],"Passed":true}</StdOut></Output>
                </UnitTestResult>
                </Results></TestRun>
                """;
        }

        CompositionRow Run() => CompositionRunner.Run(root, "ledger.json", "inventory.json", FamilyPath, platformReceipt: null,
            "report.json", apply: true, viewReceipt: "checks/receipt.json").Components.Single();

        string Status(string axis) => JsonNode.Parse(File.ReadAllText(ledger))!["components"]![0]!["axes"]![axis]!["status"]!.GetValue<string>();

        void UpdateReceipt()
        {
            temporary.Git("add", "src/View.axaml");
            WriteReceipt(temporary.Git("write-tree"));
        }

        void WriteReceipt(string revision) => File.WriteAllText(Path.Combine(root, "checks/receipt.json"), $$"""
            {
              "level":"Batch","status":"passed","partial":false,"tree":"{{revision}}",
              "legs":[{"name":"focused","status":"passed","passed":2,"failed":0},{"name":"linux","status":"passed","passed":2,"failed":0}]
            }
            """);
    }

    [Test]
    public void StatelessReason_should_require_an_explanation_for_the_reviewed_source()
    {
        const string source = "record Value(int Number);\n";
        JsonObject review = new()
        {
            ["reason"] = "Value carries a number and owns no control.",
            ["sha256"] = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source))),
        };
        CompositionRunner.StatelessReason(review, source.ReplaceLineEndings("\r\n")).Should().Contain("Value");
        Action changed = () => CompositionRunner.StatelessReason(review, "class Value : Control { }");
        changed.Should().Throw<InvalidDataException>();
        review["reason"] = " ";
        Action missing = () => CompositionRunner.StatelessReason(review, source);
        missing.Should().Throw<InvalidDataException>();
    }

    [Test]
    public void StatelessAssetReason_should_distinguish_bytes_that_decode_to_the_same_replacement_character()
    {
        byte[] image = [0x89, 0x50, 0x4e, 0x47, 0xff];
        JsonObject review = new()
        {
            ["reason"] = "Static help illustration",
            ["sha256"] = Convert.ToHexString(SHA256.HashData(image)),
        };
        CompositionRunner.StatelessAssetReason(review, image).Should().Be("Static help illustration");
        image[^1] = 0xfe;
        Action changed = () => CompositionRunner.StatelessAssetReason(review, image);
        changed.Should().Throw<InvalidDataException>();
        Action missing = () => CompositionRunner.StatelessAssetReason(review, null);
        missing.Should().Throw<InvalidDataException>();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("composition-tests-").FullName;

        internal string Git(params string[] arguments)
        {
            ProcessStartInfo start = new("git") { WorkingDirectory = Path, RedirectStandardOutput = true };
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start git.");
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            process.ExitCode.Should().Be(0);
            return output.Trim();
        }

        public void Dispose()
        {
            foreach (string file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            }

            Directory.Delete(Path, recursive: true);
        }
    }
}
