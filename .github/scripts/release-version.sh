#!/usr/bin/env bash
# 决定这次 CI 要不要发布新版本。
#
#   release-version.sh <事件名，如 push> <ref，如 refs/heads/main>
#
# 版本号只来自 Directory.Build.props（和 macOS 版同号）。规则：
#   - 版本号必须是 X.Y.Z。
#   - v<版本号> 这个 tag 已存在：这个版本已经发过，这次只构建 / 测试，不发布。
#     （改了代码没升版本号 → 不会重新发布，也不会覆盖已有的 Release。）
#   - tag 不存在：版本号必须比已发布的最新版本高，否则直接失败（防止版本号倒退或写错）。
#     只有推送到 main 时才发布；PR 上只做这项检查。
#
# 结果写到 $GITHUB_OUTPUT（version / tag / release），本地运行时打印到标准输出。
# 需要完整的 tag 列表：checkout 时用 fetch-depth: 0。
set -euo pipefail

EVENT="${1:?缺少事件名}"
REF="${2:?缺少 ref}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

fail() {
  echo "::error::$1" >&2
  exit 1
}

version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props" | head -n 1)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || fail "Directory.Build.props 的版本号“$version”不是 X.Y.Z 格式"
tag="v$version"

latest="$(git -C "$ROOT" tag --list 'v[0-9]*' | sort -V | tail -n 1)"

if git -C "$ROOT" rev-parse -q --verify "refs/tags/$tag" >/dev/null; then
  release=false
  echo "版本 $version 已经发布过（$tag 已存在），这次只构建和测试。要发布请先升 Directory.Build.props 的版本号。"
else
  if [[ -n "$latest" ]]; then
    highest="$(printf '%s\n%s\n' "$latest" "$tag" | sort -V | tail -n 1)"
    [[ "$highest" == "$tag" ]] || fail "版本号 $version 低于已发布的最新版本 ${latest#v}，不能倒退。"
  fi
  if [[ "$EVENT" == "push" && "$REF" == "refs/heads/main" ]]; then
    release=true
    echo "新版本 $version（上一个：${latest:-无}），构建通过后发布 $tag。"
  else
    release=false
    echo "新版本 $version（上一个：${latest:-无}），合并到 main 后发布。"
  fi
fi

out="${GITHUB_OUTPUT:-/dev/stdout}"
{
  echo "version=$version"
  echo "tag=$tag"
  echo "release=$release"
} >> "$out"
