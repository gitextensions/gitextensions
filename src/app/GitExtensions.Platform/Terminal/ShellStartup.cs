namespace GitExtensions.Platform.Terminal;

internal static class ShellStartup
{
    internal const string BashStartup = """
        if [[ -n $MSYSTEM ]]; then
          # Git for Windows normally starts a login shell and sets up its PATH in /etc/profile.
          [[ ! -r /etc/profile ]] || . /etc/profile
          for profile in ~/.bash_profile ~/.bash_login ~/.profile; do
            if [[ -r $profile ]]; then
              . "$profile"
              break
            fi
          done
        elif [[ -r ~/.bashrc ]]; then
          . ~/.bashrc
        fi
        # Readline's visible bell sends reverse-video sequences. Let the embedded terminal handle BEL instead.
        if [[ $(bind -v) == *'set bell-style visible'* ]]; then
          bind 'set bell-style audible'
        fi
        # Put the terminal markers after the user's prompt hooks, which may replace PS1.
        __gitextensions_prompt_markers() {
          local previous_status=$?
          local start='\[\e]133;A\a\]' end='\[\e]133;B\a\]'
          if [[ $PS1 != "$start"*"$end" ]]; then
            PS1="$start$PS1$end"
          fi
          return "$previous_status"
        }
        __gitextensions_prompt_markers || :
        if [[ $(declare -p PROMPT_COMMAND 2>/dev/null) == 'declare -a '* ]]; then
          PROMPT_COMMAND+=(__gitextensions_prompt_markers)
        elif [[ -n ${PROMPT_COMMAND-} ]]; then
          PROMPT_COMMAND+=$'\n__gitextensions_prompt_markers'
        else
          PROMPT_COMMAND=__gitextensions_prompt_markers
        fi
        PS0=$'\e]133;C\a'"${PS0-}"
        """;

    internal const string PowerShellStartup = """
        $global:__gitextensions_original_prompt = $function:prompt
        function global:prompt {
          $esc = [char]27
          "${esc}]133;A${esc}\" + (& $global:__gitextensions_original_prompt) + "${esc}]133;B${esc}\"
        }
        """;
}
