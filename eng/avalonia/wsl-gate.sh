#!/usr/bin/env bash
set -euo pipefail

# parity-scaffolding: keeps Linux build and runtime evidence reproducible until the parity gate closes.

script_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
source_root="$(cd -- "$script_dir/../.." && pwd -P)"
mirror_parent="${GITEXTENSIONS_WSL_MIRROR_PARENT:-$HOME/src}"
mirror_root="${GITEXTENSIONS_WSL_MIRROR:-$mirror_parent/gitextensions-wsl}"
marker_name="gitextensions-wsl-mirror-source"
read -r -a hang_blame <<< "${GITEXTENSIONS_GATE_BLAME:-}"
unset GITEXTENSIONS_GATE_BLAME
evidence_root="${GITEXTENSIONS_RUNTIME_EVIDENCE:-$source_root/eng/avalonia/parity-evidence/P0.6}"

usage()
{
    cat <<'EOF'
Usage:
  eng/avalonia/wsl-gate.sh sync
  eng/avalonia/wsl-gate.sh build
  eng/avalonia/wsl-gate.sh test <dotnet-test-filter>
  eng/avalonia/wsl-gate.sh test-project <project> [dotnet test arguments...]
  eng/avalonia/wsl-gate.sh gate <dotnet-test-filter>
  eng/avalonia/wsl-gate.sh runtime
  eng/avalonia/wsl-gate.sh flatpak
  eng/avalonia/wsl-gate.sh flatpak-routes [additional-smoke-filter]
  eng/avalonia/wsl-gate.sh all <dotnet-test-filter>
  eng/avalonia/wsl-gate.sh run <command> [arguments...]

Run this copy from the authoritative Windows checkout through WSL. It synchronizes source
into a guarded native-ext4 mirror while retaining Linux bin, obj, artifacts, and Flatpak
build caches. It never edits, commits, or pushes from the mirror.
EOF
}

ensure_source()
{
    case "$source_root" in
        /mnt/*) ;;
        *)
            echo "error: invoke this script from the authoritative Windows checkout under /mnt" >&2
            exit 2
            ;;
    esac
}

# Read Windows metadata with Git for Windows. Only the exported objects cross into Linux Git.
source_git()
{
    git.exe -C "$(wslpath -w "$source_root")" "$@"
}

transfer_history()
(
    bundle="$(mktemp "$mirror_parent/history.XXXXXXXX")"
    trap 'rm -- "$bundle"' EXIT
    if [[ -d "$mirror_root/.git" ]]; then
        previous="$(git -C "$mirror_root" rev-parse HEAD)"
        exclude=()
        if source_git cat-file -e "$previous^{commit}" 2>/dev/null; then
            exclude=("^$previous")
        fi
        source_git bundle create - "refs/heads/$source_branch" "${exclude[@]}" > "$bundle"
        git -C "$mirror_root" fetch --quiet --no-recurse-submodules "$bundle" "refs/heads/$source_branch"
    else
        source_git bundle create - HEAD "refs/heads/$source_branch" > "$bundle"
        git -c core.autocrlf=true -c core.safecrlf=false clone --origin source "$bundle" "$mirror_root"
        git -C "$mirror_root" remote set-url source "$source_root"
    fi
)

ensure_mirror()
{
    case "$mirror_root" in
        "$mirror_parent"/*) ;;
        *)
            echo "error: refusing unsafe mirror target '$mirror_root'" >&2
            exit 2
            ;;
    esac

    if [[ ! -d "$mirror_root/.git" ]]; then
        if [[ -e "$mirror_root" ]]; then
            echo "error: refusing to replace non-mirror path '$mirror_root'" >&2
            exit 2
        fi

        transfer_history
        git -C "$mirror_root" config core.autocrlf true
        git -C "$mirror_root" config core.safecrlf false
        git -C "$mirror_root" config core.fileMode false
        printf '%s\n' "$source_root" > "$mirror_root/.git/$marker_name"
    fi

    marker_path="$mirror_root/.git/$marker_name"
    if [[ ! -f "$marker_path" ]] || [[ "$(<"$marker_path")" != "$source_root" ]]; then
        echo "error: refusing to synchronize unrecognized target '$mirror_root'" >&2
        exit 2
    fi
}

sync_source()
{
    ensure_source
    mkdir -p "$mirror_parent"
    cd "$mirror_parent"
    [[ "$(findmnt -n -o FSTYPE -T .)" == ext4 ]] || { echo "expected an ext4 mirror parent" >&2; exit 2; }
    source_branch="$(source_git symbolic-ref --quiet --short HEAD)"
    source_head="$(source_git rev-parse HEAD)"
    ensure_mirror

    mirror_branch="$(git -C "$mirror_root" symbolic-ref --quiet --short HEAD)"
    if [[ "$source_branch" != "$mirror_branch" ]]; then
        echo "error: source branch '$source_branch' does not match mirror branch '$mirror_branch'" >&2
        exit 2
    fi

    if ! git -C "$mirror_root" cat-file -e "$source_head^{commit}" 2>/dev/null; then
        transfer_history
    fi
    git -C "$mirror_root" update-ref "refs/heads/$mirror_branch" "$source_head"
    git -C "$mirror_root" read-tree "$source_head"
    rsync -a --delete \
        --exclude=/.git/ \
        --exclude='**/.git' \
        --exclude=/.vs/ \
        --exclude=/.idea/ \
        --exclude=/artifacts/ \
        --exclude=/eng/avalonia/parity-evidence/ \
        --exclude=/eng/avalonia/parity-shots/ \
        --exclude=/eng/avalonia/flatpak/publish/ \
        --exclude='**/bin/' \
        --exclude='**/obj/' \
        "$source_root/" "$mirror_root/"
}

build_solution()
{
    cd "$mirror_root"
    dotnet restore GitExtensions.Avalonia.slnx --force-evaluate -v:minimal
    dotnet build GitExtensions.Avalonia.slnx -m:1 --no-restore -v:minimal
}

run_in_test_temp()
(
    test_temp="$(mktemp -d "$mirror_parent/t.XXXXXX")"
    trap 'rm -rf -- "$test_temp" || exit 1' EXIT
    export TMPDIR="$test_temp"
    "$@"
)

run_tests()
(
    local filter=$1
    shift
    local -a results=()
    local -a adapter=(NUnit.AssemblySelectLimit=100000)

    # eng/avalonia/gate.ps1 reads these results back through the Windows mount.
    if [[ -n "${GITEXTENSIONS_GATE_RESULTS:-}" ]]; then
        output="$(mktemp -d "$mirror_parent/ge-tests.XXXXXXXX")"
        trap 'cp -a "$output/." "$GITEXTENSIONS_GATE_RESULTS/" && rm -r -- "$output"' EXIT
        results=(--logger "trx;LogFileName=${GITEXTENSIONS_GATE_TRX:-linux-focused.trx}" --results-directory "$output")
        if [[ "${GE_COLLECT_PLATFORM_COVERAGE:-0}" == 1 ]]; then
            adapter+=(NUnit.NumberOfTestWorkers=0)
            results+=("-p:PlatformCoverage=$output/linux-coverage" --environment "GE_PLATFORM_COVERAGE=$output/linux-coverage")
        fi
    fi

    cd "$mirror_root"
    run_in_test_temp dotnet test tests/app/UnitTests/GitUI.Avalonia.Tests/GitUI.Avalonia.Tests.csproj \
        -p:BuildAvalonia=true \
        --filter "$filter" \
        -m:1 \
        --no-restore \
        -v:minimal \
        "$@" "${results[@]}" "${hang_blame[@]}" \
        -- "${adapter[@]}"
)

run_runtime_smokes()
{
    mkdir -p "$evidence_root"
    cd "$mirror_root"
    for backend in wayland x11; do
        if [[ -n "${GITEXTENSIONS_PRIVATE_XVFB:-}" ]]; then
            bash eng/avalonia/with-private-x11.sh bash eng/avalonia/linux-runtime-smoke.sh "$backend" "$evidence_root/$backend"
        else
            GITEXTENSIONS_CAPTURE_SCRIPT="$source_root/eng/avalonia/Capture-SmokeWindow.ps1" \
                eng/avalonia/linux-runtime-smoke.sh "$backend" "$evidence_root/$backend"
        fi
    done
    bash eng/avalonia/linux-credential-smoke.sh "$evidence_root/credentials-unconfined"
}

run_flatpak_routes()
(
    local app_id=$1
    local destination=$2
    local selectors=(
        DesktopRouteTests Desktop_route_should Watcher_should_ignore_only Gource_archive_extraction
        Linux_desktop_selection_should Linux_desktop_selection_inside FormUpdatesTests
        File_viewer_copy_commands ForkAndCloneForm_should_open_the_selected_search
        Avatar_settings_should_open Git_settings_should_offer_the_download
        ClipboardTests PortalShellTests FileRevealTests.Native_folder_picker FileRevealTests.Conflict_actions
        NavigationDialogTests.FormGoToCommit NavigationDialogTests.FormDonate NavigationDialogTests.FormAbout
        FormOpenDirectory_folder_picker FormApplyPatch_file_picker Apply_patch_folder_picker Format_patch_picker
        ModalDialogTests.File_picker FormViewPatch_should_keep ArchiveTests FormCreateWorktree
        GitConfigAdvancedSettingsPage_should_open_documentation Sorting_settings_should_open
        DialogContextHelpTests Output_history_should_send_link Plain_text_command_output_should_send_link
        Gource_links_should_use_the_portable_shell_boundary MergeSubmoduleTests FlatpakHostEnvironmentTests
        TerminalLauncherTests.Launch_should_forward ScriptsEngineTests.File_prompt_should_browse
        FormResetCurrentBranch_should_build Failed_plugin_should_copy Copy_context_menu_should_filter
        CreateLocalBranchesPluginTests FindLargeFilesPluginTests GitImpactPluginTests
        FormResetAnotherBranch FormCompareToBranch FormDeleteRemoteBranch FormReflog
        GitBlameParser FormSubmodules_should_validate FormFileHistory_should_remove_the_build_report
        FileRevealTests.File_context_reveal Gource_pickers_should Gource_process_should_launch
        FormClone_should_use_an_existing_non_repository_folder_as_the_destination
        Clone_folder_picker FormInit_should_block FormClone_should_recover FormPush_should_hide_PuTTY
        Scripts_settings_picker Executable_settings_picker Git_config_picker FolderBrowserButton_should_block
        CommitAutoCompleteProviderTests BrowserCommandTests BlameControl_should_copy_the_selected_commit_message VerifyTests DeleteUnusedBranchesPluginTests ReleaseNotesGeneratorPluginTests
        Quick_search_should_preserve_text_key_clipboard Revision_grid_should_preserve_home_end_copy
        FileStatusList_should_copy File_viewer_input_should_copy FormBrowse_Copy_paths_should
        XhtmlTextBlock_should_copy Native_XHTML_links_should_copy Colors_settings_input_should_reopen
        FormRemoteProcess_should_finish_without_prompting FormFixHome_should
        Azure_DevOps_settings_control GitLab_settings_control GitHub_Actions_settings_control
        FillBuildReport_should_show GotoUserManualControl_should OpenWithFileExplorer_should
        Appearance_settings_input_should GitIgnore_actions_should GitIgnore_keyboard_input_should
        FormPush_should_route_the_Azure Bug_report_button_should_open File_context_action_should_use
        Opening_a_second_revision_should Opening_a_second_conflict_side_should Open_conflict_side_should_launch
        Settings_link_should_keep_its_original Missing_git_should_offer Report_should_supply_the_original_form
        Avatar_registration_should SettingsCheckBox_should_send File_prompt_should_block_input
        Output_history_input_should_copy Compare_to_branch_should_accept Browse_compare_to_branch_should_discard
        Background_fetch_should_run_the_configured_command CommitInfoContextLinkTests
        Repository_menu_should_apply_actions_to_the_selected_history Tools_terminal_menu_should_name_the_selected_shell
        CommitInfoParagraphCopyTests ProxySwitcherPluginTests
        General_settings_should_route_the_clone_destination Settings_help_should_send_the_privacy
        Tools_terminal_menu_should Home_picker_should_start FormMergeBranch_should_open_the_strategy
        FormSubmodules_should_construct_and_display FormSubmodules_should_load_submodules
        Command_log_input_should_copy Save_to_file_should_block ForkAndCloneForm_should_route_folder_picker
        FormBrowse_file_explorer_should_open_the_active_repository_directory
        FormBrowse_terminal_hotkey_should_launch FormBrowse_terminal_toolbar_button_should_launch
        TeamCity_settings_control_should_be Gource_start_should_persist_fields
        Key_picker_cancellation_should_leave Custom_mergetool_item_should_launch
        FormVerify_should_start_Ctrl_S FormVerify_should_preserve_the_destination
        Working_directory_new_instance_should_launch Native_edit_should_handle_selection
        Update_install_policy_should_never_launch
        FormBrowse_undo_last_commit Save_history_should_export FormPull_should_initialize_a_newly_pulled
        FormPush_should_align_branch_headers FormRebase_should_update_the_selected_range
        FormRemotes_should_block_draft_input Save_conflict_side_should_publish
        OpenMergetool_should_forward_the_real_conflict_files FormSubmodules_should_remove_only
        Cherry_pick_and_revert_should_block_apply Ssh_settings_input_should_restore
        Browse_worktree_context_should_target_the_clicked_checkout FileStatusList_should_open_only_existing_worktree_files
        Browse_reveal_should AutoFindPuttyPaths_should FormAddSubmodule_should_block_draft_input Submodule_branch_picker_should_cancel
        Reset_selected_lines_should_keep EditNetSpell_should_preserve_the_original_paste
        FileStatusList_should_move_the_reviewed FileStatusList_should_preserve_exports
        FormCommit_should_start_file_drag FormBrowse_quick_revision_filter_should_reload
        FormFileHistory_should_allow_two FormCleanupRepository_should_block_filter
        Remote_process_should_validate_the_configured Dubious_ownership_actions_should FormPull_should_resolve_the_configured_merge_ref
        TestGetPlinkCompatibleUrl Clone_should_block_source_input Tools_menu_should_keep_the_current
        Missing_git_find_action_should StartPushDialog_should_pull Selected_line_patch_failures_should
        Git_tools_folder_input_should Filtered_HEAD_should_place_art
    )
    if [[ -n ${3:-} ]]; then selectors=(); fi
    selectors+=(BundledFontTests FormCommit_should_resolve_the_bundled_message_font Diff_margin_should_match_WinForms_two_column_geometry
        FormProcess_should_honor_the_Flatpak_terminal_setting
        Flatpak_checklist_should_accept_bundled_Git_without_an_override
        PowerShell_script_should_use_the_selected_transport GitUICommands_should_uninstall_only_its_own_configured_editor
        Gource_plugin_should_reject_invalid_repository_and_reset_missing_settings_only_when_confirmed
        Flatpak_script_routes_should StartShell_should_apply_the_Flatpak_shell_setting Find_large_files_form_should_generate_native_history_rewrite_scripts)
    local filter
    printf -v filter 'FullyQualifiedName~%s|' "${selectors[@]}"
    filter=${filter%|}
    if [[ -n ${3:-} && $3 != smoke ]]; then filter+="|($3)"; fi
    cd "$mirror_root"
    # /tmp is private to Flatpak. Keep the SDK and results on the native build filesystem.
    local scratch
    scratch=$(mktemp -d "$mirror_parent/.ge-routes.XXXXXXXX")
    mkdir -p "$destination"
    trap 'cp -a "$scratch/results/." "$destination/" && rm -r -- "$scratch"' EXIT
    # The normal application initializes a shared TMPDIR for tools launched on the host.
    # The test host bypasses that startup and needs its own host-visible directory.
    mkdir "$scratch/results" "$scratch/tmp"
    flatpak run --user --command=sh --cwd="$mirror_root" \
        --env=DOTNET_GENERATE_ASPNET_CERTIFICATE=false --env=DOTNET_NOLOGO=1 \
        --env=GITEXTENSIONS_DEBUG_FAIL_FAST=1 --env=DOTNET_CLI_HOME="$scratch" --env=TMPDIR="$scratch/tmp" \
        --env=GITEXTENSIONS_FLATPAK_PTY_TEST_ROOT="$scratch/tmp" \
        --env=NUGET_PACKAGES="$HOME/.nuget/packages" --env=DOTNET_CLI_TELEMETRY_OPTOUT=1 \
        "$app_id" -ec '
        test -f /.flatpak-info
        test "$FLATPAK_ID" = "$1"
        printf "%s\n" "$FLATPAK_ID" > "$2/app-id.txt"
        export PATH="$HOME/.dotnet:$PATH"
        results=$2
        filter=$3
        shift 3
        dotnet test tests/app/UnitTests/GitUI.Avalonia.Tests/GitUI.Avalonia.Tests.csproj \
            --no-build --no-restore -p:BuildAvalonia=true -m:1 -v:minimal \
            --filter "$filter" --logger "trx;LogFileName=flatpak.trx" --results-directory "$results" "$@" \
            "-p:PlatformCoverage=$results/flatpak-coverage" --environment "GE_PLATFORM_COVERAGE=$results/flatpak-coverage" \
            -- NUnit.AssemblySelectLimit=100000 NUnit.NumberOfTestWorkers=0 NUnit.WorkDirectory="$results"
        ' routes "$app_id" "$scratch/results" "$filter" "${hang_blame[@]}"
)

run_flatpak_smoke()
{
    # Keep the private builder state and host-visible Git fixtures beside the ext4 mirror.
    local -x GITEXTENSIONS_WSL_MIRROR_PARENT="$mirror_parent"
    mkdir -p "$evidence_root"
    cd "$mirror_root"
    if [[ -n "${GITEXTENSIONS_PRIVATE_XVFB:-}" ]]; then
        FLATPAK_USER_DIR="${FLATPAK_USER_DIR:-${XDG_DATA_HOME:-$HOME/.local/share}/flatpak}" \
            bash eng/avalonia/with-private-x11.sh --temporary-home bash eng/avalonia/flatpak/build-and-smoke.sh "$evidence_root/flatpak"
    else
        GITEXTENSIONS_CAPTURE_SCRIPT="$source_root/eng/avalonia/Capture-SmokeWindow.ps1" \
            eng/avalonia/flatpak/build-and-smoke.sh "$evidence_root/flatpak"
    fi
    local installed_app
    installed_app=$(python3 -c 'import json, sys; print(json.load(open(sys.argv[1]))["appId"])' "$evidence_root/flatpak/smoke.json")
    GITEXTENSIONS_FLATPAK_APP_ID="$installed_app" \
        eng/avalonia/flatpak/https-credentials-smoke.sh "$evidence_root/flatpak/credentials"
    if [[ "${GE_COLLECT_PLATFORM_COVERAGE:-0}" == 1 ]]; then
        run_flatpak_routes "$installed_app" "$evidence_root/flatpak/routes"
    else
        run_flatpak_routes "$installed_app" "$evidence_root/flatpak/routes" smoke
    fi
}

command_name=${1:-}
case "$command_name" in
    sync)
        sync_source
        ;;
    build)
        sync_source
        build_solution
        ;;
    test)
        [[ $# -eq 2 ]] || { usage >&2; exit 2; }
        sync_source
        run_tests "$2"
        ;;
    test-project)
        [[ $# -ge 2 ]] || { usage >&2; exit 2; }
        shift
        sync_source
        cd "$mirror_root"
        run_in_test_temp dotnet test "$@"
        ;;
    gate)
        [[ $# -eq 2 ]] || { usage >&2; exit 2; }
        sync_source
        build_solution
        run_tests "$2" --no-build
        ;;
    retry)
        [[ $# -eq 2 ]] || { usage >&2; exit 2; }
        ensure_source
        cd "$mirror_parent"
        ensure_mirror
        run_tests "$2" --no-build
        ;;
    runtime)
        [[ $# -eq 1 ]] || { usage >&2; exit 2; }
        sync_source
        build_solution
        run_in_test_temp run_runtime_smokes
        ;;
    flatpak-routes)
        [[ $# -le 2 ]] || { usage >&2; exit 2; }
        sync_source
        run_flatpak_routes "${GITEXTENSIONS_FLATPAK_APP_ID:-com.github.gitextensions.GitExtensions.Avalonia.P83Smoke}" "$evidence_root/flatpak/routes" "${2:-}"
        ;;
    flatpak)
        [[ $# -eq 1 ]] || { usage >&2; exit 2; }
        sync_source
        run_flatpak_smoke
        ;;
    all)
        [[ $# -eq 2 ]] || { usage >&2; exit 2; }
        sync_source
        build_solution
        run_tests "$2"
        run_in_test_temp run_runtime_smokes
        run_flatpak_smoke
        ;;
    run)
        [[ $# -ge 2 ]] || { usage >&2; exit 2; }
        shift
        sync_source
        cd "$mirror_root"
        exec "$@"
        ;;
    -h|--help|help)
        usage
        ;;
    *)
        usage >&2
        exit 2
        ;;
esac
