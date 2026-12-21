#!/bin/bash
# Liga as atualizações. Rode uma vez, no Mac de onde as versões serão publicadas.
#   bash configurar-atualizacoes.sh https://seu-site.com.br/brisa/appcast.xml
# O endereço é onde ficará a lista de versões; os arquivos de cada versão vão para a mesma pasta.
set -euo pipefail
cd "$(dirname "$0")"

FEED="${1:-}"
if [[ ! "$FEED" =~ ^https://[^[:space:]]+\.xml$ ]]; then
    echo "Use um endereço https terminado em .xml, por exemplo:"
    echo "  bash configurar-atualizacoes.sh https://seu-site.com.br/brisa/appcast.xml"
    exit 1
fi

echo "Baixando o Sparkle..."
swift package resolve
TOOLS="$(dirname "$(find .build/artifacts -name generate_keys -type f | head -1)")"

# A chave privada fica nas Chaves do macOS e nunca sai deste Mac. Na primeira vez, é criada.
if ! KEY="$("$TOOLS/generate_keys" -p 2>/dev/null)"; then
    "$TOOLS/generate_keys" >/dev/null
    KEY="$("$TOOLS/generate_keys" -p)"
fi

set_key() {
    /usr/libexec/PlistBuddy -c "Set :$1 $2" Info.plist 2>/dev/null \
        || /usr/libexec/PlistBuddy -c "Add :$1 string $2" Info.plist
}
set_key SUFeedURL "$FEED"
set_key SUPublicEDKey "$KEY"

echo
echo "Pronto. O Info.plist agora aponta para $FEED"
echo
echo "IMPORTANTE: faça uma cópia da chave privada e guarde fora deste Mac (gerenciador de senhas"
echo "ou pendrive criptografado). Sem ela, ninguém que já tem o Brisa recebe versões novas."
echo "Quem tiver a chave pode assinar versões falsas: não a deixe na Mesa nem em Documentos,"
echo "que vão para o iCloud quando a sincronização delas está ligada. Para exportar:"
echo "  \"$TOOLS/generate_keys\" -x \"\$TMPDIR/chave-brisa.txt\""
echo "Copie o conteúdo para o gerenciador de senhas e apague o arquivo:"
echo "  rm \"\$TMPDIR/chave-brisa.txt\""
