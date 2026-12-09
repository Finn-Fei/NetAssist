#!/bin/bash
# 本地 CI：与 .github/workflows/ci.yml 等价的一键校验（编译 + 测试）。
# 编译告警视为错误（当前基线 0 警告），防止质量回归。
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TEST_PROJECT="$(cd "$ROOT/.." && pwd)/NetAssist.Tests/NetAssist.Tests.csproj"

DOTNET="dotnet"
if [ -x "$HOME/.dotnet/dotnet" ]; then
  DOTNET="$HOME/.dotnet/dotnet"
fi
export PATH="$(dirname "$DOTNET"):$PATH"

echo "==> 编译（-warnaserror）"
"$DOTNET" build "$ROOT/NetAssist.csproj" -c Release -warnaserror

echo "==> 单元测试"
"$DOTNET" test "$TEST_PROJECT" -c Release

echo "CI 通过"
