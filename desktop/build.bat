@echo off
rem Build no Windows com o csc.exe que vem no .NET Framework 4.x (C# 5). Saidas em desktop\bin\.
rem Fontes de Comum sao compiladas junto de cada exe (sem DLL extra para instalar).
rem System.Device.dll NAO e referenciado: a localizacao usa reflexao (Comum\Localizacao.cs).
setlocal
cd /d "%~dp0"

set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "%FW%\csc.exe" set "FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319"
if not exist "%FW%\csc.exe" (
  echo ERRO: csc.exe do .NET Framework 4.x nao encontrado.
  exit /b 1
)
set "CSC=%FW%\csc.exe"
if not exist bin mkdir bin

set "OPTS=/nologo /langversion:5 /optimize+ /platform:anycpu"
set "REFS=/r:"%FW%\System.dll" /r:"%FW%\System.Core.dll" /r:"%FW%\System.Web.Extensions.dll" /r:"%FW%\System.Security.dll" /r:"%FW%\System.Management.dll""
set "REFSUI=%REFS% /r:"%FW%\System.Windows.Forms.dll" /r:"%FW%\System.Drawing.dll""

echo == AcessoTI.exe (quiosque)
"%CSC%" %OPTS% /target:winexe /out:bin\AcessoTI.exe %REFSUI% Comum\*.cs Quiosque\*.cs
if errorlevel 1 goto erro

echo == Testes.exe
"%CSC%" %OPTS% /target:exe /out:bin\Testes.exe /main:AcessoTI.Testes.Programa %REFSUI% /r:"%FW%\System.ServiceProcess.dll" Comum\*.cs Quiosque\LogicaQuiosque.cs Agente\Diagnostico.cs Agente\RustDesk.cs Agente\Atualizador.cs Agente\Telemetria.cs Agente\LogicaAgente.cs Ferramentas\*.cs Testes\*.cs
if errorlevel 1 goto erro

rem Espaco reservado para o Agente e as Ferramentas (outro engenheiro), mesmo padrao:
if exist Agente\*.cs (
  echo == AgenteTI.exe
  "%CSC%" %OPTS% /target:exe /out:bin\AgenteTI.exe %REFS% /r:"%FW%\System.ServiceProcess.dll" /r:"%FW%\System.Configuration.Install.dll" Comum\*.cs Agente\*.cs
  if errorlevel 1 goto erro
)
if exist Ferramentas\*.cs (
  echo == AssinarAtualizacao.exe
  "%CSC%" %OPTS% /target:exe /out:bin\AssinarAtualizacao.exe %REFS% Comum\*.cs Ferramentas\*.cs
  if errorlevel 1 goto erro
)

echo OK
echo Para testar: bin\Testes.exe
exit /b 0

:erro
echo FALHOU
exit /b 1
