Build APK no servidor
=====================

Este repositório contém um script `build_server.sh` para gerar o APK Android usando Buildozer em um servidor Linux (Debian/Ubuntu).

Passos rápidos (no servidor):

1. Faça o clone do repositório ou copie o projeto para o servidor.
2. Torne o script executável:

```bash
chmod +x build_server.sh
```

3. Execute:

```bash
./build_server.sh
```

Observações:
- O script instala dependências via `apt` (assumindo Ubuntu/Debian). Se o servidor usa outro gerenciador de pacotes, instale Python3, JDK17, unzip, make, gcc manualmente.
- Na primeira execução o Buildozer baixará o Android SDK/NDK e outras dependências — isso pode levar bastante tempo e espaço em disco.
- Após a conclusão, o APK estará em `bin/` (por exemplo `bin/inventario_lock-0.1-debug.apk`).
- Para instalar no tablet sem ADB: copie o APK para o tablet via Google Drive, Samba, HTTP ou pendrive e instale via gerenciador de arquivos.
