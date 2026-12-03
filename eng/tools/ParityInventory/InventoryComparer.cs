namespace GitExtensions.ParityInventory;

// parity-scaffolding: Produces concrete source-parity findings from two extracted inventories.
internal static class InventoryComparer
{
    public static InventoryComparison Compare(SourceInventory original, SourceInventory twin)
    {
        FrameworkComparisonInputs frameworkInputs = FrameworkDeviationClassifier.Classify(original, twin);
        SourceInventory comparableOriginal = frameworkInputs.Original;
        SourceInventory comparableTwin = frameworkInputs.Twin;
        List<FunctionalFinding> findings = [];
        CompareParts(comparableOriginal, comparableTwin, findings);
        CompareMembers(comparableOriginal, comparableTwin, findings);
        CompareMemberDetails(comparableOriginal, comparableTwin, findings);
        CompareMemberOrder(comparableOriginal, comparableTwin, findings);
        CompareEventWiring(comparableOriginal.EventWiring, comparableTwin.EventWiring, findings);
        CompareDesignerProperties(comparableOriginal.DesignerProperties, comparableTwin.DesignerProperties, findings);
        CompareSet(comparableOriginal.EventHandlers, comparableTwin.EventHandlers, value => value, "events", "event.handler", findings);
        CompareMenuSequences(comparableOriginal.Menus, comparableTwin.Menus, findings);
        CompareSet(comparableOriginal.HotkeyCommandIds, comparableTwin.HotkeyCommandIds, value => value, "hotkeys", "hotkey.command", findings);
        CompareSet(comparableOriginal.Settings, comparableTwin.Settings, SettingKey, "settings", "setting", findings);
        CompareSet(comparableOriginal.TranslationStrings, comparableTwin.TranslationStrings, item => item.Name,
            "translations", "translation.string", findings);
        CompareSet(comparableOriginal.TranslationKeys, comparableTwin.TranslationKeys, item => item.Key,
            "translations", "translation.key", findings);
        InventoryComparison commentComparison = CommentInventoryComparer.Compare(comparableOriginal, comparableTwin);
        findings.AddRange(commentComparison.Findings);

        HashSet<string> originalTranslationKeys = comparableOriginal.TranslationKeys
            .Select(item => item.Key)
            .ToHashSet(StringComparer.Ordinal);
        foreach (TranslationKeyEntry entry in comparableTwin.TranslationKeys.Where(item =>
                     !item.InEnglishCatalog && !originalTranslationKeys.Contains(item.Key)))
        {
            findings.Add(NewFinding(
                "translations",
                "translation.not-in-english",
                $"translation/{entry.Key}",
                $"Twin emits translation key '{entry.Key}' which is absent from English.xlf.",
                null,
                entry.Origin));
        }

        return FindingAudienceClassifier.Classify(original, twin, new InventoryComparison
        {
            Findings = findings
                .OrderBy(finding => finding.Category, StringComparer.Ordinal)
                .ThenBy(finding => finding.Code, StringComparer.Ordinal)
                .ThenBy(finding => finding.Path, StringComparer.Ordinal)
                .ThenBy(finding => finding.OriginalValue, StringComparer.Ordinal)
                .ThenBy(finding => finding.TwinValue, StringComparer.Ordinal)
                .ToArray(),
            DependentFindings = [],
            AdaptedComments = commentComparison.AdaptedComments,
            AcceptedFrameworkDeviations = frameworkInputs.Deviations
        });
    }

    private static void CompareDesignerProperties(
        IReadOnlyList<DesignerPropertyEntry> original,
        IReadOnlyList<DesignerPropertyEntry> twin,
        List<FunctionalFinding> findings)
    {
        ILookup<(string Target, string Property), DesignerPropertyEntry> native = twin.ToLookup(entry => (entry.Target, entry.Property));
        foreach (DesignerPropertyEntry source in original.Where(entry => entry.ApplicationProperty)
                     .DistinctBy(entry => (entry.Target, entry.Property)))
        {
            string target = $"{source.Target}.{source.Property}";
            IReadOnlyList<DesignerPropertyEntry> candidates = native[(source.Target, source.Property)].ToArray();
            if (candidates.Count == 0)
            {
                findings.Add(NewFinding(
                    "designer-properties",
                    "designer-property.missing",
                    $"designer-property/{target}",
                    $"Designer assignment '{target}' is missing from the twin.",
                    source.Value,
                    null));
            }
            else if (bool.TryParse(source.Value, out bool originalValue)
                     && candidates.All(entry => bool.TryParse(entry.Value, out bool value) && value != originalValue))
            {
                findings.Add(NewFinding(
                    "designer-properties",
                    "designer-property.value",
                    $"designer-property/{target}",
                    $"Designer assignment '{target}' has a different value in the twin.",
                    source.Value,
                    candidates[0].Value));
            }
        }
    }

    private static void CompareParts(
        SourceInventory original,
        SourceInventory twin,
        List<FunctionalFinding> findings)
    {
        HashSet<string> twinPaths = twin.Parts.Select(part => part.Path).ToHashSet(StringComparer.Ordinal);
        foreach (SourcePart part in original.Parts)
        {
            string expected = part.ExpectedTwinPath
                ?? throw new InvalidDataException("Original source part is missing its expected twin path.");
            if (!twinPaths.Contains(expected))
            {
                findings.Add(NewFinding(
                    "structure",
                    "partial.missing",
                    $"part/{expected}",
                    $"Original partial '{part.Path}' has no twin at '{expected}'.",
                    part.Path,
                    null));
            }
        }
    }

    internal static IReadOnlyList<MemberMatch> GetMemberMatches(SourceInventory original, SourceInventory twin)
    {
        FrameworkComparisonInputs comparable = FrameworkDeviationClassifier.Classify(original, twin);
        return MatchComparableMembers(comparable.Original, comparable.Twin);
    }

    private static IReadOnlyList<MemberMatch> MatchComparableMembers(SourceInventory original, SourceInventory twin) =>
        MemberMatcher.Match(original.Members, twin.Members, original.Parts.ToDictionary(
            part => part.Path, part => part.ExpectedTwinPath ?? part.Path, StringComparer.Ordinal));

    private static void CompareMembers(SourceInventory original, SourceInventory twin, List<FunctionalFinding> findings)
    {
        foreach (MemberMatch match in MatchComparableMembers(original, twin))
        {
            if (match.Original is null || match.Twin is null)
            {
                bool missing = match.Twin is null;
                findings.Add(NewFinding("members", missing ? "member.missing" : "member.extra",
                    $"member/{match.Key}",
                    missing ? $"Original member '{match.Key}' is missing from the twin." : $"Twin has extra member '{match.Key}'.",
                    match.Original?.ToString(), match.Twin?.ToString()));
            }
        }
    }

    private static void CompareMemberOrder(
        SourceInventory original,
        SourceInventory twin,
        List<FunctionalFinding> findings)
    {
        foreach (string? scope in original.Members.Select(member => member.ContainingType).Distinct(StringComparer.Ordinal))
        {
            CompareMemberOrderWithinType(
                original with { Members = original.Members.Where(member => member.ContainingType == scope).ToArray() },
                twin with { Members = twin.Members.Where(member => member.ContainingType == scope).ToArray() },
                findings);
        }
    }

    private static void CompareMemberOrderWithinType(
        SourceInventory original,
        SourceInventory twin,
        List<FunctionalFinding> findings)
    {
        MemberMatch[] matches = MatchComparableMembers(original, twin)
            .Where(match => match.Original is not null && match.Twin is not null
                && !IsGeneratedMarkupField(match.Original) && !IsGeneratedMarkupField(match.Twin)).ToArray();
        Dictionary<string, int> originalOrder = matches.OrderBy(match => Array.IndexOf(original.Members.ToArray(), match.Original!))
            .Select((match, order) => (match.Key, Order: order))
            .ToDictionary(item => item.Key, item => item.Order, StringComparer.Ordinal);
        Dictionary<string, int> expectedTwinPartOrder = original.Parts
            .Select((part, order) => (Part: part.ExpectedTwinPath
                ?? throw new InvalidDataException("Original source part is missing its expected twin path."), Order: order))
            .GroupBy(item => item.Part, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Min(item => item.Order), StringComparer.Ordinal);
        Dictionary<string, int> twinOrder = matches
            .OrderBy(match => expectedTwinPartOrder.GetValueOrDefault(match.Twin!.Part, int.MaxValue))
            .ThenBy(match => match.Twin!.Part, StringComparer.Ordinal)
            .ThenBy(match => match.Twin!.Order)
            .Select((match, order) => (match.Key, Order: order))
            .ToDictionary(item => item.Key, item => item.Order, StringComparer.Ordinal);
        foreach ((string key, int order) in originalOrder)
        {
            if (twinOrder[key] != order)
            {
                findings.Add(NewFinding(
                    "members",
                    "member.order",
                    $"member/{key}",
                    $"Member '{key}' appears at relative order {order} in the original and {twinOrder[key]} in the twin.",
                    order.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    twinOrder[key].ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
    }

    private static void CompareMemberDetails(
        SourceInventory original,
        SourceInventory twin,
        List<FunctionalFinding> findings)
    {
        Dictionary<string, string> expectedTwinParts = original.Parts.ToDictionary(
            part => part.Path,
            part => part.ExpectedTwinPath
                ?? throw new InvalidDataException("Original source part is missing its expected twin path."),
            StringComparer.Ordinal);
        foreach (MemberMatch match in MatchComparableMembers(original, twin)
                     .Where(match => match.Original is not null && match.Twin is not null))
        {
            MemberEntry originalMember = match.Original!;
            MemberEntry twinMember = match.Twin!;
            string expectedPart = expectedTwinParts[originalMember.Part];
            if (!string.Equals(expectedPart, twinMember.Part, StringComparison.Ordinal))
            {
                findings.Add(NewFinding(
                    "members",
                    "member.partial",
                    $"member/{match.Key}/part",
                    $"Member '{match.Key}' is declared in a different partial.",
                    originalMember.Part,
                    twinMember.Part));
            }

            if (!string.Equals(originalMember.Accessibility, twinMember.Accessibility, StringComparison.Ordinal))
            {
                findings.Add(NewFinding(
                    "members",
                    "member.accessibility",
                    $"member/{match.Key}/accessibility",
                    $"Member '{match.Key}' has different accessibility.",
                    originalMember.Accessibility,
                    twinMember.Accessibility));
            }

            if (!MemberSignaturesMatch(originalMember, twinMember))
            {
                findings.Add(NewFinding(
                    "members",
                    "member.signature",
                    $"member/{match.Key}/signature",
                    $"Member '{match.Key}' has a different signature.",
                    originalMember.Signature,
                    twinMember.Signature));
            }
        }
    }

    private static void CompareSet<T>(
        IEnumerable<T> original,
        IEnumerable<T> twin,
        Func<T, string> keySelector,
        string category,
        string codePrefix,
        List<FunctionalFinding> findings)
    {
        Dictionary<string, T> originalItems = original.GroupBy(keySelector, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        Dictionary<string, T> twinItems = twin.GroupBy(keySelector, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach ((string key, T value) in originalItems)
        {
            if (!twinItems.ContainsKey(key))
            {
                findings.Add(NewFinding(
                    category,
                    $"{codePrefix}.missing",
                    $"{codePrefix}/{key}",
                    $"Original {codePrefix.Replace('.', ' ')} '{key}' is missing from the twin.",
                    Format(value),
                    null));
            }
        }

        foreach ((string key, T value) in twinItems)
        {
            if (!originalItems.ContainsKey(key))
            {
                findings.Add(NewFinding(
                    category,
                    $"{codePrefix}.extra",
                    $"{codePrefix}/{key}",
                    $"Twin has extra {codePrefix.Replace('.', ' ')} '{key}'.",
                    null,
                    Format(value)));
            }
        }
    }

    private static void CompareEventWiring(
        IReadOnlyList<EventWireEntry> original,
        IReadOnlyList<EventWireEntry> twin,
        List<FunctionalFinding> findings)
    {
        EventWireEntry[] originalItems = original
            .GroupBy(RawEventKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        EventWireEntry[] twinItems = twin
            .GroupBy(RawEventKey, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        HashSet<int> matchedTwinIndexes = [];
        foreach (EventWireEntry originalItem in originalItems)
        {
            int twinIndex = Enumerable.Range(0, twinItems.Length).FirstOrDefault(
                index => !matchedTwinIndexes.Contains(index)
                    && string.Equals(EventKey(originalItem), EventKey(twinItems[index]), StringComparison.Ordinal),
                -1);
            if (twinIndex >= 0)
            {
                matchedTwinIndexes.Add(twinIndex);
                continue;
            }

            string key = RawEventKey(originalItem);
            findings.Add(NewFinding(
                "events",
                "event.wiring.missing",
                $"event.wiring/{key}",
                $"Original event wiring '{key}' is missing from the twin.",
                Format(originalItem),
                null));
        }

        for (int index = 0; index < twinItems.Length; index++)
        {
            if (matchedTwinIndexes.Contains(index))
            {
                continue;
            }

            EventWireEntry twinItem = twinItems[index];
            string key = RawEventKey(twinItem);
            findings.Add(NewFinding(
                "events",
                "event.wiring.extra",
                $"event.wiring/{key}",
                $"Twin has extra event wiring '{key}'.",
                null,
                Format(twinItem)));
        }
    }

    private static void CompareMenuSequences(
        IReadOnlyList<MenuEntry> original,
        IReadOnlyList<MenuEntry> twin,
        List<FunctionalFinding> findings)
    {
        string[] parents = original.Select(item => item.Parent)
            .Concat(twin.Select(item => item.Parent))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(parent => parent, StringComparer.Ordinal)
            .ToArray();
        foreach (string parent in parents)
        {
            MenuEntry[] originalItems = original.Where(item => item.Parent == parent)
                .OrderBy(item => item.Order).ToArray();
            MenuEntry[] twinItems = twin.Where(item => item.Parent == parent)
                .OrderBy(item => item.Order).ToArray();
            int[,] lengths = new int[originalItems.Length + 1, twinItems.Length + 1];
            for (int originalIndex = originalItems.Length - 1; originalIndex >= 0; originalIndex--)
            {
                for (int twinIndex = twinItems.Length - 1; twinIndex >= 0; twinIndex--)
                {
                    lengths[originalIndex, twinIndex] = MenuIdentity(originalItems[originalIndex]) == MenuIdentity(twinItems[twinIndex])
                        ? lengths[originalIndex + 1, twinIndex + 1] + 1
                        : Math.Max(lengths[originalIndex + 1, twinIndex], lengths[originalIndex, twinIndex + 1]);
                }
            }

            int source = 0;
            int target = 0;
            while (source < originalItems.Length || target < twinItems.Length)
            {
                if (source < originalItems.Length
                    && target < twinItems.Length
                    && MenuIdentity(originalItems[source]) == MenuIdentity(twinItems[target]))
                {
                    source++;
                    target++;
                }
                else if (target < twinItems.Length
                         && (source == originalItems.Length
                             || lengths[source, target + 1] > lengths[source + 1, target]))
                {
                    MenuEntry item = twinItems[target++];
                    findings.Add(NewFinding(
                        "menus",
                        "menu.item.extra",
                        $"menu.item/{MenuKey(item)}",
                        $"Twin has extra menu item '{MenuKey(item)}'.",
                        null,
                        Format(item)));
                }
                else
                {
                    MenuEntry item = originalItems[source++];
                    findings.Add(NewFinding(
                        "menus",
                        "menu.item.missing",
                        $"menu.item/{MenuKey(item)}",
                        $"Original menu item '{MenuKey(item)}' is missing from the twin.",
                        Format(item),
                        null));
                }
            }
        }
    }

    private static string MenuIdentity(MenuEntry item) => $"{item.Kind}:{item.Name}";

    private static FunctionalFinding NewFinding(
        string category,
        string code,
        string path,
        string message,
        string? originalValue,
        string? twinValue) =>
        new()
        {
            Category = category,
            Code = code,
            Path = path,
            Message = message,
            OriginalValue = originalValue,
            TwinValue = twinValue
        };

    internal static string MemberKey(MemberEntry item) => MemberMatcher.OverloadKey(item);

    internal static string MemberGroupKey(MemberEntry item) => item.ContainingType is null
        ? $"{item.Kind}:{item.Name}" : $"{item.ContainingType}/{item.Kind}:{item.Name}";

    private static bool IsGeneratedMarkupField(MemberEntry item) =>
        item.Kind == "field" && item.Part.EndsWith(".axaml", StringComparison.Ordinal);

    private static bool MemberSignaturesMatch(MemberEntry original, MemberEntry twin)
    {
        if (string.Equals(
                NormalizeSignatureForComparison(original.Signature),
                NormalizeSignatureForComparison(twin.Signature),
                StringComparison.Ordinal))
        {
            return true;
        }

        // AXAML stores the CLR namespace in an xmlns declaration, while XElement.LocalName only
        // exposes the control type. Compare the same local type identity for generated fields.
        return IsGeneratedMarkupField(twin)
            && string.Equals(
                UnqualifyFieldType(original.Signature),
                UnqualifyFieldType(twin.Signature),
                StringComparison.Ordinal);
    }

    private static string NormalizeSignatureForComparison(string signature) =>
        signature.Replace("( ", "(", StringComparison.Ordinal)
            .Replace(" )", ")", StringComparison.Ordinal)
            .Replace(" ,", ",", StringComparison.Ordinal);

    private static string UnqualifyFieldType(string signature)
    {
        int separator = signature.LastIndexOf(' ');
        if (separator < 0)
        {
            return signature;
        }

        string type = signature[..separator];
        int namespaceSeparator = type.LastIndexOf('.');
        return $"{type[(namespaceSeparator + 1)..]}{signature[separator..]}";
    }

    private static string EventKey(EventWireEntry item) =>
        $"{item.Target}.{NormalizeEventName(item.Event)}->{item.Handler}";

    private static string RawEventKey(EventWireEntry item) =>
        $"{item.Target}.{NormalizeLegacyEventName(item.Event)}->{item.Handler}";

    private static string NormalizeEventName(string eventName) =>
        eventName switch
        {
            // Framework constraint: these Avalonia events are the direct lifecycle equivalents
            // of the WinForms events used by ported handlers.
            "SelectedIndexChanged" or "SelectionChanged" => "selectionChanged",
            "Resize" or "SizeChanged" => "sizeChanged",
            "Enter" or "GotFocus" => "focusEntered",
            "Leave" or "LostFocus" => "focusLeft",
            "MouseMove" or "PointerMoved" => "pointerMoved",
            "MouseLeave" or "PointerExited" => "pointerExited",
            "MouseClick" or "MouseUp" or "PointerReleased" => "pointerReleased",
            "MouseDown" or "PointerPressed" => "pointerPressed",
            "DoubleClick" or "CellMouseDoubleClick" or "DoubleTapped" => "doubleTapped",
            "PreviewKeyDown" or "KeyDown" => "keyDown",
            "KeyPress" or "TextInput" => "textInput",
            "DragDrop" or "Drop" => "dragDrop",
            _ => eventName
        };

    private static string NormalizeLegacyEventName(string eventName) =>
        eventName switch
        {
            "SelectedIndexChanged" or "SelectionChanged" => "selectionChanged",
            "Resize" or "SizeChanged" => "sizeChanged",
            "Enter" or "GotFocus" => "focusEntered",
            "Leave" or "LostFocus" => "focusLeft",
            _ => eventName
        };

    private static string MenuKey(MenuEntry item) => $"{item.Parent}/{item.Order}:{item.Name}";

    private static string SettingKey(SettingEntry item) => $"{item.Access}:{item.Key}";

    private static string Format<T>(T value) => value?.ToString() ?? string.Empty;
}
