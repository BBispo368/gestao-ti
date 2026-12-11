#!/usr/bin/env bash
# Script de build para servidor Linux (Debian/Ubuntu).
# Execute na raiz do projeto onde está o buildozer.spec

set -euo pipefail

echo "==> Atualizando pacotes"
if command -v apt >/dev/null 2>&1; then
  sudo apt update
  sudo apt install -y python3 python3-venv python3-pip openjdk-17-jdk git unzip build-essential
else
  echo "Atenção: este script pressupõe um sistema baseado em apt (Debian/Ubuntu)." >&2
fi

echo "==> Criando venv"
python3 -m venv .venv
source .venv/bin/activate
pip install --upgrade pip
pip install buildozer

echo "==> Iniciando buildozer (pode baixar SDK/NDK - isso leva tempo)"
buildozer android debug

echo "==> Build finalizada. APK estará em bin/"
