using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;

namespace GitCommandsTests;

public sealed class ArgumentBuilderExtensionsTests
{
    [Test]
    public void Adds_conditional_parameters()
    {
        Test(
            "foo true",
            new ArgumentBuilder
            {
                "foo",
                { true, "true" }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { false, "true" }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { true, "" }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { true, (string?)null }
            });

        static void Test(string expected, ArgumentBuilder command)
        {
            command.ToString().Should().Be(expected);
        }
    }

    [Test]
    public void Adds_conditional_if_else_parameters()
    {
        Test(
            "foo true",
            new ArgumentBuilder
            {
                "foo",
                { true, "true", "false" }
            });

        Test(
            "foo false",
            new ArgumentBuilder
            {
                "foo",
                { false, "true", "false" }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { true, "", "" }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { false, "", "" }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { true, null, null }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { false, null, null }
            });

        static void Test(string expected, ArgumentBuilder command)
        {
            command.ToString().Should().Be(expected);
        }
    }

    [Test]
    public void Adds_enumerable_parameters()
    {
        Test(
            "foo a b c",
            [
                "foo",
                new[] { "a", "b", "c" }
            ]);

        Test(
            "foo",
            [
                "foo",
                Enumerable.Empty<string>()
            ]);

        Test(
            "foo",
            [
                "foo",
                (IEnumerable<string>?)null
            ]);

        static void Test(string expected, ArgumentBuilder command)
        {
            command.ToString().Should().Be(expected);
        }
    }

    [Test]
    public void Adds_conditional_enumerable_parameters()
    {
        Test(
            "foo a b c",
            new ArgumentBuilder
            {
                "foo",
                { true, new[] { "a", "b", "c" } }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { false, new[] { "a", "b", "c" } }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { true, Enumerable.Empty<string>() }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { false, Enumerable.Empty<string>() }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { true, (IEnumerable<string>?)null }
            });

        Test(
            "foo",
            new ArgumentBuilder
            {
                "foo",
                { false, (IEnumerable<string>?)null }
            });

        static void Test(string expected, ArgumentBuilder command)
        {
            command.ToString().Should().Be(expected);
        }
    }

    [Test]
    public void Handles_all_enum_members()
    {
        Test<ForcePushOptions>();
        Test<PartialCloneFilter>();
        Test<UntrackedFilesMode>();
        Test<IgnoreSubmodulesMode>();
        Test<GitBisectOption>();

        void Test<T>()
        {
            System.Reflection.MethodInfo? method = typeof(ArgumentBuilderExtensions).GetMethod(
                nameof(ArgumentBuilderExtensions.Add),
                [
                    typeof(ArgumentBuilder),
                    typeof(T)
                ]);

            method.Should().NotBeNull();

            foreach (T member in Enum.GetValues(typeof(T)))
            {
                ArgumentBuilder args = [];

                ((Action)(() => method!.Invoke(null, [args, member]))).Should().NotThrow();
            }
        }
    }

    [Test]
    public void Handle_artificial_objectid()
    {
        ((Action)(() => new ArgumentBuilder
        {
            ObjectId.WorkTreeId
        })).Should().Throw<ArgumentException>();
        ((Action)(() => new ArgumentBuilder
        {
            ObjectId.IndexId
        })).Should().Throw<ArgumentException>();
        ((Action)(() => new ArgumentBuilder
        {
            ObjectId.CombinedDiffId
        })).Should().Throw<ArgumentException>();
    }

    [Test]
    public void Add_PartialCloneFilter_ensure_all_switches_are_handled()
    {
        new ArgumentBuilder { PartialCloneFilter.None }.ToString().Should().BeEmpty();
        new ArgumentBuilder { PartialCloneFilter.Blobless }.ToString().Should().Be("--filter=blob:none");
        new ArgumentBuilder { PartialCloneFilter.Treeless }.ToString().Should().Be("--filter=tree:0");

        ((Action)(() => _ = new ArgumentBuilder { (PartialCloneFilter)999 }))
            .Should().Throw<System.ComponentModel.InvalidEnumArgumentException>();
    }

    [Test]
    public void Add_ForcePushOptions_ensure_all_switches_are_handled()
    {
        foreach (int mode in Enum.GetValues<ForcePushOptions>())
        {
            // unimplemented switches will result in InvalidEnumArgumentException
            ArgumentBuilder args =
            [
                (ForcePushOptions)mode
            ];
        }
    }

    [Test]
    public void Add_GitBisectOption_ensure_all_switches_are_handled()
    {
        foreach (int mode in Enum.GetValues<GitBisectOption>())
        {
            // unimplemented switches will result in InvalidEnumArgumentException
            ArgumentBuilder args =
            [
                (GitBisectOption)mode
            ];
        }
    }

    [Test]
    public void Add_IgnoreSubmodulesMode_ensure_all_switches_are_handled()
    {
        foreach (int mode in Enum.GetValues<IgnoreSubmodulesMode>())
        {
            // unimplemented switches will result in InvalidEnumArgumentException
            ArgumentBuilder args =
            [
                (IgnoreSubmodulesMode)mode
            ];
        }
    }

    [Test]
    public void Add_CleanMode_ensure_all_switches_are_handled()
    {
        foreach (int mode in Enum.GetValues<CleanMode>())
        {
            // unimplemented switches will result in InvalidEnumArgumentException
            ArgumentBuilder args =
            [
                (CleanMode)mode
            ];
        }
    }

    [Test]
    public void Add_ResetMode_ensure_all_switches_are_handled()
    {
        foreach (int mode in Enum.GetValues<ResetMode>())
        {
            // unimplemented switches will result in InvalidEnumArgumentException
            ArgumentBuilder args =
            [
                (ResetMode)mode
            ];
        }
    }

    // 14: 'checkout name1'
    // 20: 'checkout name1 name2'
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 15, new string[] { "checkout name1", "checkout name2", "checkout name3" }, new int[] { 1, 1, 1 })]
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 16, new string[] { "checkout name1", "checkout name2", "checkout name3" }, new int[] { 1, 1, 1 })]
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 20, new string[] { "checkout name1", "checkout name2", "checkout name3" }, new int[] { 1, 1, 1 })]
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 21, new string[] { "checkout name1 name2", "checkout name3" }, new int[] { 2, 1 })]

    // With base length
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 25, new string[] { "checkout name1", "checkout name2", "checkout name3" }, new int[] { 1, 1, 1 }, 10)]
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 26, new string[] { "checkout name1", "checkout name2", "checkout name3" }, new int[] { 1, 1, 1 }, 10)]
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 30, new string[] { "checkout name1", "checkout name2", "checkout name3" }, new int[] { 1, 1, 1 }, 10)]
    [TestCase("checkout", new string[] { "name1", "name2", "name3" }, 31, new string[] { "checkout name1 name2", "checkout name3" }, new int[] { 2, 1 }, 10)]
    public void BuildBatchArguments_builder_work_as_expected(string command, string[] arguments, int maxLength, string[] expected, int[] expectedCounts,
        int baseLength = 0)
    {
        List<BatchArgumentItem> batch = new GitArgumentBuilder(command)
            .BuildBatchArguments(arguments, baseLength, maxLength);

        string[] args = [.. batch.Select(item => item.Argument.ToString())];
        int[] counts = [.. batch.Select(item => item.BatchItemsCount)];

        args.Should().Equal(expected);
        counts.Should().Equal(expectedCounts);
    }

    // 8: 'checkout'
    // 14: 'checkout name1'
    [TestCase("checkout", new string[] { "a", "b", "c" }, 7)]
    [TestCase("checkout", new string[] { "a", "b", "c" }, 8)]
    [TestCase("checkout", new string[] { "a", "b", "c" }, 9)]
    [TestCase("checkout", new string[] { "a", "b", "name1" }, 14)]
    [TestCase("checkout", new string[] { "name1", "b", "a" }, 14)]

    // With base length
    [TestCase("checkout", new string[] { "a", "b", "c" }, 17, 10)]
    [TestCase("checkout", new string[] { "a", "b", "c" }, 18, 10)]
    [TestCase("checkout", new string[] { "a", "b", "c" }, 19, 10)]
    [TestCase("checkout", new string[] { "a", "b", "name1" }, 24, 10)]
    [TestCase("checkout", new string[] { "name1", "b", "a" }, 24, 10)]
    public void BuildBatchArguments_builder_throw_invalid_argument_exception(string command, string[] arguments, int maxLength,
        int baseLength = 0)
    {
        ((Action)(() => new GitArgumentBuilder(command).BuildBatchArguments(arguments, baseLength, maxLength))).Should().Throw<ArgumentException>();
    }
}
