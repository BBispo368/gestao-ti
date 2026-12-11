@echo off
setlocal

echo ============================================================
echo GERANDO EXECUTAVEL - SISTEMA DE INVENTARIO
echo ============================================================
echo.

:: Muda para o diretório do script para garantir caminhos relativos
cd /d "%~dp0"

:: Verifica se o ambiente virtual existe
if not exist "..\.venv" (
    echo [ERRO] Ambiente virtual (.venv) nao encontrado na raiz do projeto.
    echo Execute o script de setup primeiro.
    pause
    exit /b 1
)

echo [1/4] Limpando builds anteriores (dist/, build/)...
if exist "dist" ( rd /s /q "dist" )
if exist "build" ( rd /s /q "build" )
echo.

echo [2/4] Instalando/Atualizando dependencias via requirements.txt...
..\.venv\Scripts\pip install -r requirements.txt
echo.

echo.
echo [3/4] Gerando .exe com PyInstaller...
echo (Isso pode levar alguns minutos...)
echo.

:: Corrigido o caminho para --add-data para encontrar o customtkinter dentro do ambiente virtual.
..\.venv\Scripts\pyinstaller --noconfirm --onefile --windowed --name "AcessoTI" ^
--add-data "..\.venv\Lib\site-packages\customtkinter;customtkinter/" ^
--icon="app_icon.ico" ^
"--clean" ^
login_screen.py

echo.
echo [4/4] Verificando resultado...
if exist "dist\AcessoTI.exe" (
    echo ============================================================
    echo SUCESSO! O arquivo foi gerado em: python/dist/AcessoTI.exe
    echo ============================================================
) else (
    echo ============================================================
    echo [ERRO] Falha ao gerar o executavel. Verifique as mensagens acima.
    echo ============================================================
)
endlocal
pause
