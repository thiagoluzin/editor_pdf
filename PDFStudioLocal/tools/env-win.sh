#!/usr/bin/env bash
# Ambiente Windows para shells que nao herdam as variaveis de pastas.
#
# Sintoma (quando este arquivo e necessario):
#   NuGet.targets(782,5): error : Value cannot be null. (Parameter 'path1')
# O NuGet calcula %ProgramData%\NuGet e %APPDATA%\NuGet; se PROGRAMDATA ou
# APPDATA nao existirem no ambiente, ele aborta antes de restaurar qualquer
# pacote. Nao e defeito do codigo nem da solucao.
#
# Num console normal do Windows (cmd, PowerShell, Terminal) essas variaveis
# ja existem e este arquivo nao e necessario.
#
# Uso:
#   source tools/env-win.sh     # completa o ambiente neste shell
#   dotnetw build -c Release    # atalho: dotnet com o ambiente corrigido
#   dotnetw test
set -u

# Deriva o perfil sem hardcodar o nome do usuario.
_WIN_USERPROFILE="${USERPROFILE:-}"
if [ -z "$_WIN_USERPROFILE" ]; then
    if [ -n "${USER:-}" ] && [ -d "/c/Users/$USER" ]; then
        _WIN_USERPROFILE="C:\\Users\\$USER"
    else
        _WIN_USERPROFILE="C:\\Users\\$(whoami 2>/dev/null | sed 's#.*\\\\##')"
    fi
fi

_uwp=$(echo "$_WIN_USERPROFILE" | sed 's#\\\\#/#g')   # C:\Users\X -> C:/Users/X
_uwp_posix=$(echo "$_uwp" | sed 's#^C:#/c#')          # C:/Users/X -> /c/Users/X

export OS="${OS:-Windows_NT}"
export PROGRAMFILES="${PROGRAMFILES:-C:\\Program Files}"
# PROGRAMFILES(X86) tem parenteses: o bash nao aceita em `export`.
# Ele so e aplicavel via `env`, por isso fica apenas em WINENV (usado por dotnetw).
export COMMONPROGRAMFILES="${COMMONPROGRAMFILES:-C:\\Program Files\\Common Files}"
export PROGRAMDATA="${PROGRAMDATA:-C:\\ProgramData}"
export ALLUSERSPROFILE="${ALLUSERSPROFILE:-C:\\ProgramData}"
export USERPROFILE="$_WIN_USERPROFILE"
export APPDATA="${APPDATA:-$_WIN_USERPROFILE\\AppData\\Roaming}"
export LOCALAPPDATA="${LOCALAPPDATA:-$_WIN_USERPROFILE\\AppData\\Local}"

# dotnet costuma ficar fora do PATH nesses shells.
if [ -x "/c/Program Files/dotnet/dotnet.exe" ]; then
    case ":$PATH:" in
        *":/c/Program Files/dotnet:"*) ;;
        *) export PATH="$PATH:/c/Program Files/dotnet" ;;
    esac
fi

dotnetw() { env "${WINENV[@]}" dotnet "$@"; }

WINENV=(
  "OS=$OS"
  "PROGRAMFILES=$PROGRAMFILES"
  "PROGRAMFILES(X86)=C:\\Program Files (x86)"
  "COMMONPROGRAMFILES=$COMMONPROGRAMFILES"
  "PROGRAMDATA=$PROGRAMDATA"
  "ALLUSERSPROFILE=$ALLUSERSPROFILE"
  "USERPROFILE=$USERPROFILE"
  "APPDATA=$APPDATA"
  "LOCALAPPDATA=$LOCALAPPDATA"
)

echo "env-win: ambiente Windows completado (USERPROFILE=$USERPROFILE)"
echo "env-win: use 'dotnetw build' / 'dotnetw test' se o shell nao exportar as variaveis."
