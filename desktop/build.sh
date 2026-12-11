#!/usr/bin/env bash
# Build no Linux com mono (mcs, C# 5). Saídas em desktop/bin/.
# Fontes de Comum são compiladas junto de cada exe (sem DLL extra para instalar).
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p bin
MCS="mcs -langversion:5 -sdk:4.8 -nologo -warnaserror+ -optimize+"
REFS_BASE="-r:System.dll -r:System.Core.dll -r:System.Web.Extensions.dll -r:System.Security.dll -r:System.Management.dll"
REFS_UI="$REFS_BASE -r:System.Windows.Forms.dll -r:System.Drawing.dll"

echo "== AcessoTI.exe (quiosque)"
$MCS -target:winexe -out:bin/AcessoTI.exe $REFS_UI Comum/*.cs Quiosque/*.cs

echo "== Testes.exe"
# Testes referenciam a lógica do quiosque (sem a tela/Program: WinForms não é exercitado).
AGENTE_TESTAVEL="Agente/Diagnostico.cs Agente/RustDesk.cs Agente/Atualizador.cs Agente/Telemetria.cs Agente/LogicaAgente.cs"
$MCS -target:exe -out:bin/Testes.exe -main:AcessoTI.Testes.Programa $REFS_UI -r:System.ServiceProcess.dll Comum/*.cs Quiosque/LogicaQuiosque.cs $AGENTE_TESTAVEL Ferramentas/*.cs Testes/*.cs

# Espaço reservado: desktop/Agente e desktop/Ferramentas (outro engenheiro) — mesmo padrão:
#   $MCS -target:exe -out:bin/AgenteTI.exe $REFS_BASE -r:System.ServiceProcess.dll Comum/*.cs Agente/*.cs
#   $MCS -target:exe -out:bin/AssinarAtualizacao.exe $REFS_BASE Comum/*.cs Ferramentas/*.cs
if [ -d Agente ] && ls Agente/*.cs >/dev/null 2>&1; then
  echo "== AgenteTI.exe"
  $MCS -target:exe -out:bin/AgenteTI.exe $REFS_BASE -r:System.ServiceProcess.dll -r:System.Configuration.Install.dll Comum/*.cs Agente/*.cs
fi
if [ -d Ferramentas ] && ls Ferramentas/*.cs >/dev/null 2>&1; then
  echo "== AssinarAtualizacao.exe"
  $MCS -target:exe -out:bin/AssinarAtualizacao.exe $REFS_BASE Comum/*.cs Ferramentas/*.cs
fi
echo "OK"
