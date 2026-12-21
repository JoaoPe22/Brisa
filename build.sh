#!/bin/bash
# Compila o Brisa e monta o Brisa.app.
#   bash build.sh               gera build/Brisa.app para este Mac
#   bash build.sh --universal   para Intel e Apple Silicon (precisa do Xcode completo)
#   bash build.sh --install     também copia para /Applications
set -euo pipefail
cd "$(dirname "$0")"

if ! xcode-select -p >/dev/null 2>&1; then
    echo "Faltam as ferramentas da Apple. Rode: xcode-select --install"
    exit 1
fi

ARCHS=()
INSTALL=""
for arg in "$@"; do
    case "$arg" in
        --universal) ARCHS=(--arch arm64 --arch x86_64) ;;
        --install) INSTALL=1 ;;
        *) echo "Opção desconhecida: $arg"; exit 1 ;;
    esac
done

echo "Compilando..."
swift build -c release ${ARCHS[@]+"${ARCHS[@]}"}
BIN_DIR="$(swift build -c release ${ARCHS[@]+"${ARCHS[@]}"} --show-bin-path)"

APP="build/Brisa.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$APP/Contents/Frameworks"
cp "$BIN_DIR/Brisa" "$APP/Contents/MacOS/Brisa"
cp Info.plist "$APP/Contents/Info.plist"
cp AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"

# Sparkle (atualizações). ditto preserva os atalhos internos do framework e a assinatura dele.
SPARKLE="$(find "$BIN_DIR" -maxdepth 2 -name Sparkle.framework | head -1)"
if [ -z "$SPARKLE" ]; then
    echo "Não achei o Sparkle.framework em $BIN_DIR"
    exit 1
fi
ditto "$SPARKLE" "$APP/Contents/Frameworks/Sparkle.framework"
if ! otool -l "$APP/Contents/MacOS/Brisa" | grep -q "@executable_path/../Frameworks"; then
    install_name_tool -add_rpath "@executable_path/../Frameworks" "$APP/Contents/MacOS/Brisa"
fi

# Assinatura local (ad hoc). O Sparkle já vem assinado pelos autores dele.
codesign --force --sign - "$APP"

if [ -n "$INSTALL" ]; then
    rm -rf "/Applications/Brisa.app"
    ditto "$APP" "/Applications/Brisa.app"
    echo "Instalado em /Applications/Brisa.app"
else
    echo "Pronto: $APP   (abra com: open $APP)"
fi
