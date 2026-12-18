# 8BitDo Manager 0.1

Портативное приложение Windows x64 для чтения настроек 8BitDo Retro 108 по USB. Это неофициальный проект. Приложение не изменяет настройки и прошивку клавиатуры, не устанавливает драйвер и не записывает вводимый текст.

## Запуск

1. Скопируйте `8BitDoManager.exe` из `artifacts/8BitDoManager` в удобную папку и запустите. Для автономной сборки установка .NET и Ultimate Software не требуется.
2. Подключите Retro 108 кабелем USB. Окно обновляется при подключении и отключении. Для повторного чтения нажмите «Обновить» или F5.
3. «Доп. кнопки» показывает A, B и K1–K8. «Все назначения» дополнительно показывает обычные клавиши с назначениями или макросами. Коды неизвестных действий выводятся в шестнадцатеричном виде.
4. Кнопки в верхней панели меняют язык и тему. Выбор сохраняется рядом с EXE в `8BitDoManager.settings.json`. Если папка недоступна для записи, выбор действует до закрытия приложения.

При нескольких совместимых клавиатурах окно показывает первую. Остальные модели и приёмник 2,4 ГГц доступны только для обнаружения. Bluetooth не проверялся. Во время чтения не меняйте профиль в другой программе. При ошибке обмена старые назначения убираются с экрана.

Имя профиля берётся из памяти клавиатуры. Положение кнопки Profile неизвестно. В списке макросов видны назначенные им клавиши. Прочерк означает отсутствие данных, знак ≈ у заряда обозначает предварительную оценку. Подробности собраны в [описании протокола](docs/RETRO108.md).

## Сборка и проверки

Нужны Windows и SDK .NET 10. Из корня проекта в PowerShell можно использовать установленный SDK или локальную копию в `.tools\dotnet`.

```powershell
$dotnet = if (Test-Path .tools\dotnet\dotnet.exe) { '.\.tools\dotnet\dotnet.exe' } else { 'dotnet' }
& $dotnet build -c Release
& $dotnet run -c Release --no-build --project tests/Checks
& $dotnet run -c Release --no-build --project tests/WindowChecks
& $dotnet run -c Release --no-build --project src/Manager
```

Оба набора проверок по умолчанию автономные. Проверки окна имитируют отключение и подключение через WM_DEVICECHANGE. Чтобы проверить настоящее устройство, выполните отдельную команду чтения.

```powershell
& $dotnet run -c Release --no-build --project tests/Checks -- --read
```

Для сборки одного автономного EXE выполните следующую команду. При первом запуске сборки понадобится доступ к NuGet для получения пакетов .NET.

```powershell
& $dotnet publish src/Manager -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o artifacts/8BitDoManager
```

[План версий и дальнейшие этапы](ROADMAP.md) · [Правила разработки](AGENTS.md)
