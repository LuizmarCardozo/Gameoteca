@echo off
REM ============================================================================
REM  Gameoteca - gera as versoes otimizadas para distribuicao
REM
REM  Uso: de dois cliques neste arquivo (precisa do .NET 8 SDK instalado no seu PC
REM  e de internet na primeira vez, para baixar os componentes de publicacao).
REM
REM  Gera DUAS pastas dentro de "publish":
REM    Gameoteca-x64  -> Windows de 64 bits (maioria dos PCs, inclusive os fortes)
REM    Gameoteca-x86  -> Windows de 32 bits (comum em PCs fracos de 2 GB de RAM)
REM
REM  Cada pasta e AUTOSSUFICIENTE: o PC de destino NAO precisa ter o .NET instalado.
REM  Basta copiar a pasta (ou zipar) e rodar Gameoteca.exe.
REM
REM  ReadyToRun = o codigo ja vem pre-compilado, entao o app abre bem mais rapido em
REM  processador fraco (nao precisa "compilar na hora" a cada abertura).
REM ============================================================================
setlocal
cd /d "%~dp0"

echo.
echo [1/2] Gerando versao 64 bits...
dotnet publish Gameoteca.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o "publish\Gameoteca-x64"
if errorlevel 1 goto erro

echo.
echo [2/2] Gerando versao 32 bits...
dotnet publish Gameoteca.csproj -c Release -r win-x86 --self-contained true -p:PublishReadyToRun=true -o "publish\Gameoteca-x86"
if errorlevel 1 goto erro

echo.
echo Pronto! As versoes estao na pasta "publish".
echo  - Windows 64 bits: publish\Gameoteca-x64\Gameoteca.exe
echo  - Windows 32 bits: publish\Gameoteca-x86\Gameoteca.exe
echo (Em duvida? Em Configuracoes ^> Sistema ^> Sobre, veja "Tipo de sistema".)
pause
exit /b 0

:erro
echo.
echo Algo deu errado na publicacao. Role a tela para cima para ver a mensagem de erro.
pause
exit /b 1
