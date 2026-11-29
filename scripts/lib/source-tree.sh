# Sourced by scripts/deploy.sh (and by the tests). Not meant to be run.
#
# source_tree <repo> <commit> <spec>   prints the git tree sha of a component's source directories at <commit>.
#
# The tree is built with plumbing only (ls-tree -z of the commit's TOP LEVEL, a filter on the entry names, mktree -z), so nothing is checked out
# and the same sha comes out of a shallow clone, a full clone and the bare cache core keeps. A commit that changes nothing this component is
# built from leaves its sourceTree unchanged. MUD.Core/Deployment/RepoInspector.cs implements the SAME rule in C#; MUD.Tests runs both on one
# repository and compares. Change one, change the other.
#
# <spec>:  core            every top-level entry except MUD.Web*, MUD.Telnet* and MUD.Modules.*
#          web             MUD.Web, MUD.Contracts, MUD.Data
#          telnet          MUD.Telnet, MUD.Telnet.Host, MUD.CoreApi, MUD.CoreApi.Client, MUD.Contracts
#          module:<Dir>    <Dir> (the module's project folder, e.g. MUD.Modules.Desert), MUD.Modules.Sdk, MUD.Contracts

source_tree_includes() { # <spec> <top-level name>
    local spec="$1" name="$2" dir
    case "$spec" in
        core)
            case "$name" in MUD.Web*|MUD.Telnet*|MUD.Modules.*) return 1 ;; esac
            return 0 ;;
        web)
            case "$name" in MUD.Web|MUD.Contracts|MUD.Data) return 0 ;; esac
            return 1 ;;
        telnet)
            case "$name" in MUD.Telnet|MUD.Telnet.Host|MUD.CoreApi|MUD.CoreApi.Client|MUD.Contracts) return 0 ;; esac
            return 1 ;;
        module:*)
            dir="${spec#module:}"
            [ -n "$dir" ] || return 1
            case "$name" in "$dir"|MUD.Modules.Sdk|MUD.Contracts) return 0 ;; esac
            return 1 ;;
    esac
    return 1
}

source_tree() { # <repo> <commit> <spec>
    local repo="$1" commit="$2" spec="$3" entry name
    git -C "$repo" ls-tree -z "$commit" | {
        while IFS= read -r -d '' entry; do
            name="${entry#*$'\t'}"
            if source_tree_includes "$spec" "$name"; then printf '%s\0' "$entry"; fi
        done
    } | git -C "$repo" mktree -z
}
