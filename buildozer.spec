[app]
title = Inventario LockDemo
package.name = inventario_lock
package.domain = org.example
source.dir = python
version = 0.1
# Presume que você usará Python 3.10+ no buildozer/android
requirements = python3,kivy,requests,pyjnius
# ícone e presplash opcionais
#icon.filename = %(source.dir)s/icon.png

# Android settings
orientation = portrait
android.api = 33
android.minapi = 21
android.arch = armeabi-v7a

# Permissões necessárias
android.permissions = WAKE_LOCK, RECEIVE_BOOT_COMPLETED, INTERNET

# Solicita que a activity seja lançada como launcher (aparece como app normal)
# Observação: para agir como tela inicial (home) o usuário terá que escolher este app como padrão de Launcher
android.meta_data = 

# Permissões adicionais para Device Admin / kiosk
android.permissions = WAKE_LOCK, RECEIVE_BOOT_COMPLETED, INTERNET, REQUEST_IGNORE_BATTERY_OPTIMIZATIONS

# Adiciona código nativo/Java e recursos para DeviceAdmin/Accessibility
android.add_src = android_src
android.add_assets = 

[buildozer]
log_level = 2
warn_on_root = 1

# Extras (opcional)

# Para incluir arquivos *.kv ou outros recursos:
# include_exts = kv,atlas,png,jpg,xml
