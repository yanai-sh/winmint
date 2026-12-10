using System.ComponentModel;

using WinMint.Orchestrator;
using WinMint.Wizard.ViewModels;

namespace WinMint.Tests;

/// <summary>Wizard behavior through the shell and each stage's public binding interface.</summary>
public sealed class WizardViewModelTests
{
    [Fact]
    public async Task Replan_reports_an_unknown_chip_key_as_status_instead_of_throwing()
    {
        using WizardViewModel vm = Vm();
        vm.Software.Chips.Browsers.Add(new ChipItem("not-in-catalog", "Nope", isSelected: true));

        await vm.ReplanAsync(TestContext.Current.CancellationToken);

        Assert.True(vm.Source.Status.IsError);
        Assert.Contains("packages.catalog.unknown", vm.Source.Status.Message, StringComparison.Ordinal);
        Assert.Contains("not-in-catalog", vm.Source.Status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Close_without_a_host_window_is_a_no_op()
    {
        using WizardViewModel vm = Vm();

        Assert.True(vm.CloseCommand.CanExecute(null));
        Exception? exception = Record.Exception(() => vm.CloseCommand.Execute(null));
        Assert.Null(exception);
        Assert.Equal("Source", vm.StageLabel);
        Assert.Equal(0, vm.StepIndex);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public void Close_with_a_host_window_invokes_close_delegate()
    {
        int closeCount = 0;
        using WizardViewModel vm = new(storage: null, close: () => closeCount++, sourceMedia: null);

        Assert.True(vm.CloseCommand.CanExecute(null));
        vm.CloseCommand.Execute(null);

        Assert.Equal(1, closeCount);
    }

    [Fact]
    public void Footer_prompts_for_iso_then_ready_or_bake_in_password()
    {
        using WizardViewModel vm = Vm();
        Assert.Equal("Select a Windows ISO to begin.", vm.FooterStatus);
        Assert.False(vm.FooterWarn);
        Assert.False(vm.FooterReady);

        string iso = Path.Combine(Path.GetTempPath(), "winmint-footer-" + Guid.NewGuid().ToString("N") + ".iso");
        File.WriteAllText(iso, "iso-stub");
        try
        {
            vm.Source.SourceIsoPath = iso;
            Assert.True(vm.FooterWarn);
            Assert.False(vm.FooterReady);
            Assert.Contains("password", vm.FooterStatus, StringComparison.OrdinalIgnoreCase);

            vm.Account.Password = "secret";
            Assert.True(vm.FooterReady);
            Assert.False(vm.FooterWarn);
            Assert.Equal("Ready · ISO · winmint", vm.FooterStatus);
            Assert.DoesNotContain("Test", vm.FooterStatus, StringComparison.Ordinal);
            Assert.DoesNotContain("Release", vm.FooterStatus, StringComparison.Ordinal);
            Assert.DoesNotContain("Lane", vm.FooterStatus, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(iso);
        }
    }

    [Fact]
    public void Chip_glyph_uses_first_two_compact_letters()
    {
        Assert.Equal("VS", new ChipItem("vscode", "VS Code").Glyph);
        Assert.Equal("Z", new ChipItem("zen", "Z").Glyph);
    }

    [Fact]
    public void First_existing_iso_path_skips_non_iso_and_missing()
    {
        string iso = Path.Combine(Path.GetTempPath(), "winmint-drop-" + Guid.NewGuid().ToString("N") + ".iso");
        File.WriteAllText(iso, "iso-stub");
        try
        {
            Assert.Equal(
                iso,
                SourceStageViewModel.FirstExistingIsoPath(["notes.txt", iso, "missing.iso"]));
            Assert.Null(SourceStageViewModel.FirstExistingIsoPath(["notes.txt", "missing.iso"]));
        }
        finally
        {
            File.Delete(iso);
        }
    }

    [Fact]
    public async Task Picker_recovers_missing_default_preview_is_redacted_and_invalid_raw_edit_revokes_apply()
    {
        string iso = Path.Combine(Path.GetTempPath(), "winmint-picker-" + Guid.NewGuid().ToString("N") + ".iso");
        File.WriteAllText(iso, "iso-stub");
        try
        {
            PickerProbe probe = new();
            using WizardViewModel vm = new(storage: null, close: null, sourceMedia: probe);
            vm.Account.Password = "do-not-show-me";
            vm.Source.SourceIsoPath = iso;
            await WaitForProbeAsync(vm);

            WimIndexInfo available = Assert.Single(vm.Source.WimIndexes);
            Assert.True(vm.Source.IsWimPickerVisible);
            Assert.Null(vm.Source.SelectedWimIndex);
            Assert.Contains("wim.probe.indexMissing", vm.Source.Status.Message, StringComparison.Ordinal);

            vm.Source.SelectedWimIndex = available;
            await vm.ReplanAsync(TestContext.Current.CancellationToken);

            Assert.True(vm.CanBuild);
            Assert.DoesNotContain("do-not-show-me", vm.Review!.Summary.PreviewJson, StringComparison.Ordinal);
            Assert.DoesNotContain("\"password\"", vm.Review.Summary.PreviewJson, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"username\": \"winmint\"", vm.Review.Summary.PreviewJson, StringComparison.Ordinal);

            vm.Account.GeoId = "not-an-integer";

            Assert.False(vm.CanBuild);
            Assert.Null(vm.Review);
        }
        finally
        {
            File.Delete(iso);
        }
    }

    [Fact]
    public async Task Wizard_merge_keeps_curated_packages_and_deduplicates_advanced_ids()
    {
        string iso = Path.Combine(Path.GetTempPath(), "winmint-merge-" + Guid.NewGuid().ToString("N") + ".iso");
        File.WriteAllText(iso, "iso-stub");
        try
        {
            using WizardViewModel vm = new(storage: null, close: null, sourceMedia: new PickerProbe());
            vm.Account.Password = "lab-only";
            vm.Source.SourceIsoPath = iso;
            await WaitForProbeAsync(vm);
            vm.Source.SelectedWimIndex = Assert.Single(vm.Source.WimIndexes);

            vm.Software.Chips.Browsers.Single(chip => chip.Id == "brave").IsSelected = true;
            vm.Software.Chips.Editors.Single(chip => chip.Id == "cursor").IsSelected = true;
            vm.Software.Desktop.SelectTaskbarCommand.Execute("yasb");
            vm.Software.Advanced.Winget = "AmN.yasb";

            await vm.ReplanAsync(TestContext.Current.CancellationToken);

            Assert.NotNull(vm.Review);
            using System.Text.Json.JsonDocument profile =
                System.Text.Json.JsonDocument.Parse(vm.Review!.Summary.PreviewJson);
            string[] winget = [.. profile.RootElement
                .GetProperty("packages")
                .GetProperty("winget")
                .EnumerateArray()
                .Select(static id => id.GetString()!)];
            Assert.Contains("Brave.Brave", winget);
            Assert.Contains("Anysphere.Cursor", winget);
            Assert.Equal(1, winget.Count(id => id.Equals("AmN.yasb", StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            File.Delete(iso);
        }
    }

    [Fact]
    public async Task Source_stage_retries_stale_probe_after_unrelated_draft_revision()
    {
        string iso = Path.Combine(Path.GetTempPath(), "winmint-probe-retry-" + Guid.NewGuid().ToString("N") + ".iso");
        File.WriteAllText(iso, "iso-stub");
        try
        {
            QueuedProbe probe = new();
            using WizardViewModel vm = new(storage: null, close: null, sourceMedia: probe);
            vm.Source.SourceIsoPath = iso;
            await probe.WaitForCallsAsync(1);

            // Flip Wi-Fi so the draft revision actually moves.
            vm.Account.RequireWifi = true;
            probe.Complete(0);
            await probe.WaitForCallsAsync(2);

            Assert.True(vm.Source.IsWimProbeBusy);
            probe.Complete(1);
            await WaitForProbeAsync(vm);

            Assert.True(vm.Source.IsWimPickerVisible);
            Assert.NotNull(vm.Source.SelectedWimIndex);
            Assert.Single(vm.Source.WimIndexes);
        }
        finally
        {
            File.Delete(iso);
        }
    }

    private static WizardViewModel Vm() => new(storage: null, close: null, sourceMedia: null);

    private static async Task WaitForProbeAsync(WizardViewModel vm)
    {
        if (!vm.Source.IsWimProbeBusy)
        {
            return;
        }

        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(SourceStageViewModel.IsWimProbeBusy) or null or ""
                && !vm.Source.IsWimProbeBusy)
            {
                done.TrySetResult();
            }
        }

        vm.Source.PropertyChanged += OnPropertyChanged;
        try
        {
            if (!vm.Source.IsWimProbeBusy)
            {
                return;
            }

            await done.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            vm.Source.PropertyChanged -= OnPropertyChanged;
        }

        Assert.False(vm.Source.IsWimProbeBusy);
    }

    private sealed class PickerProbe : ISourceMediaProbe
    {
        private static WimIndexInfo Available { get; } =
            new(7, "Windows 11 Pro", "aarch64", "Professional", "10.0.26100.1", "26100");

        public Task<Result<IReadOnlyList<WimIndexInfo>, Failure>> ListIndexesAsync(
            string sourceIsoPath,
            CancellationToken cancellationToken = default) =>
            TestIso.List(Available);

        public Task<Result<SourceMediaReview, Failure>> ProbeAsync(
            string sourceIsoPath,
            int wimIndex,
            CancellationToken cancellationToken = default)
        {
            SelectedWim? selected = wimIndex == Available.Index
                ? new(
                    Available.Index,
                    Available.Name,
                    Available.Architecture,
                    Available.Edition,
                    Available.Version,
                    Available.Build)
                : null;
            return Task.FromResult(Result.Ok<SourceMediaReview, Failure>(
                new(
                    Path.GetFullPath(sourceIsoPath),
                    TestIso.Identity(sourceIsoPath),
                    Array.AsReadOnly([Available]),
                    selected,
                    selected is null
                        ? new(
                            wimIndex,
                            "wim.probe.indexMissing",
                            $"Source ISO does not contain WIM index {wimIndex}.")
                        : null)));
        }
    }

    private sealed class QueuedProbe : ISourceMediaProbe
    {
        private readonly Lock _gate = new();
        private readonly List<TaskCompletionSource<Result<IReadOnlyList<WimIndexInfo>, Failure>>> _calls = [];
        private readonly List<(int Count, TaskCompletionSource Ready)> _waiters = [];

        public Task<Result<IReadOnlyList<WimIndexInfo>, Failure>> ListIndexesAsync(
            string sourceIsoPath,
            CancellationToken cancellationToken = default)
        {
            TaskCompletionSource<Result<IReadOnlyList<WimIndexInfo>, Failure>> completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _calls.Add(completion);
                int count = _calls.Count;
                for (int i = _waiters.Count - 1; i >= 0; i--)
                {
                    if (count >= _waiters[i].Count)
                    {
                        _waiters[i].Ready.TrySetResult();
                        _waiters.RemoveAt(i);
                    }
                }
            }

            return completion.Task;
        }

        public Task<Result<SourceMediaReview, Failure>> ProbeAsync(
            string sourceIsoPath,
            int wimIndex,
            CancellationToken cancellationToken = default)
        {
            WimIndexInfo row = new(wimIndex, "Windows 11 Pro", "arm64", "Professional", "10.0.26100.1", "26100");
            return Task.FromResult(Result.Ok<SourceMediaReview, Failure>(
                new(
                    Path.GetFullPath(sourceIsoPath),
                    TestIso.Identity(sourceIsoPath),
                    [row],
                    new(row.Index, row.Name, row.Architecture, row.Edition, row.Version, row.Build))));
        }

        public async Task WaitForCallsAsync(int count)
        {
            TaskCompletionSource? waiter;
            lock (_gate)
            {
                if (_calls.Count >= count)
                {
                    return;
                }

                waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, waiter));
            }

            await waiter.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            lock (_gate)
            {
                Assert.True(_calls.Count >= count, $"Expected {count} probe calls, got {_calls.Count}.");
            }
        }

        public void Complete(int call)
        {
            WimIndexInfo row = new(
                BuildMachineEdition.DefaultWimIndex(),
                "Windows 11 Pro",
                "arm64",
                "Professional",
                "10.0.26100.1",
                "26100");
            TaskCompletionSource<Result<IReadOnlyList<WimIndexInfo>, Failure>> target;
            lock (_gate)
            {
                target = _calls[call];
            }

            target.SetResult(Result.Ok<IReadOnlyList<WimIndexInfo>, Failure>([row]));
        }
    }
}
