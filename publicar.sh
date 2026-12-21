#!/bin/bash
# Publica uma versão nova para quem já tem o Brisa.
#   bash publicar.sh 0.7.0
# Notas da versão (opcional): antes de rodar, escreva atualizacoes/Brisa-0.7.0.md.
# Precisa ter rodado, uma vez, configurar-atualizacoes.sh.
set -euo pipefail
cd "$(dirname "$0")"

VERSION="${1:-}"
if [[ ! "$VERSION" =~ ^[0-9]+(\.[0-9]+)*$ ]]; then
    echo "Diga a versão nova, por exemplo: bash publicar.sh 0.7.0"
    exit 1
fi
PLIST="Info.plist"
read_key() { /usr/libexec/PlistBuddy -c "Print :$1" "$PLIST" 2>/dev/null; }
if ! FEED="$(read_key SUFeedURL)" || ! read_key SUPublicEDKey >/dev/null; then
    echo "As atualizações ainda não foram ligadas. Rode antes:"
    echo "  bash configurar-atualizacoes.sh https://seu-site.com.br/brisa/appcast.xml"
    exit 1
fi
FOLDER="atualizacoes"
ZIP="$FOLDER/Brisa-$VERSION.zip"
if [ -e "$ZIP" ]; then
    echo "A versão $VERSION já foi publicada: $ZIP"
    exit 1
fi

# O Sparkle compara CFBundleVersion: ele precisa sempre subir.
BUILD=$(( $(read_key CFBundleVersion) + 1 ))
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $VERSION" "$PLIST"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $BUILD" "$PLIST"

bash build.sh --universal

# As versões anteriores ficam na pasta: o Sparkle as usa para gerar atualizações menores.
mkdir -p "$FOLDER"
ditto -c -k --sequesterRsrc --keepParent build/Brisa.app "$ZIP"

# Assina o arquivo e a lista de versões com a chave guardada nas Chaves do macOS.
TOOLS="$(dirname "$(find .build/artifacts -name generate_appcast -type f | head -1)")"
"$TOOLS/generate_appcast" \
    --download-url-prefix "${FEED%/*}/" \
    --embed-release-notes \
    -o "$FOLDER/${FEED##*/}" \
    "$FOLDER"

echo
echo "Versão $VERSION ($BUILD) pronta."
echo "Envie TODO o conteúdo da pasta $FOLDER/ para: ${FEED%/*}/"
echo "(a lista ${FEED##*/} por último, depois dos arquivos .zip e .delta)."
