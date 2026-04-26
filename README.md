# Практическое занятие №3 — HTTP Monitor

**Дисциплина:** Программирование корпоративных систем  
**Преподаватель:** Яковлев Михаил Сергеевич  
**Технологии:** WPF · HttpClient · HttpListener · OxyPlot · .NET 8

---

## Требования

| Компонент | Минимальная версия |
|---|---|
| Windows | 10 / 11 |
| .NET SDK | 8.0 (Windows) |
| Visual Studio / VS Code | любой (см. ниже) |

> **Важно:** WPF работает только на Windows. На macOS/Linux запустить нельзя.

---

## Способ 1 — Visual Studio 2022 (самый простой)

### 1. Установка
Скачайте **Visual Studio 2022 Community** (бесплатно):  
https://visualstudio.microsoft.com/ru/

При установке выберите воркload:
- ✅ **Разработка классических приложений .NET**

### 2. Открытие проекта
```
File → Open → Project/Solution → выберите HttpMonitorApp.csproj
```

### 3. Восстановление пакетов
Visual Studio сделает это автоматически при открытии.  
Или вручную: `Ctrl+Shift+B` (Build).

### 4. Запуск
Нажмите **F5** или кнопку ▶ «HttpMonitorApp».

---

## Способ 2 — Visual Studio Code + .NET CLI

### 1. Установка необходимых компонентов

#### .NET 8 SDK
Скачать: https://dotnet.microsoft.com/download/dotnet/8.0  
Выберите: **.NET 8 SDK → Windows x64**

Проверить установку:
```powershell
dotnet --version
# Должно вывести: 8.x.x
```

#### VS Code
Скачать: https://code.visualstudio.com/

#### Расширения для VS Code
Откройте VS Code и установите расширения (Ctrl+Shift+X):
- **C# Dev Kit** (от Microsoft) — подсветка, IntelliSense
- **C#** (от Microsoft) — запуск и отладка

### 2. Открытие проекта в VS Code

```powershell
# Перейдите в папку с проектом
cd C:\путь\до\HttpMonitorApp

# Откройте VS Code
code .
```

Или через меню: `File → Open Folder → выберите папку HttpMonitorApp`

### 3. Восстановление NuGet-пакетов

Откройте терминал в VS Code (`Ctrl+\`` `) и выполните:

```powershell
dotnet restore
```

Должно вывести что-то вроде:
```
  Restored HttpMonitorApp.csproj (in 3,42 sec).
```

### 4. Сборка проекта

```powershell
dotnet build
```

Успешный вывод:
```
Build succeeded.
  0 Warning(s)
  0 Error(s)
```

### 5. Запуск

```powershell
dotnet run
```

Или через VS Code:
- Нажмите `F5`
- Выберите **.NET 5+ and .NET Core**
- VS Code создаст файл `.vscode/launch.json` автоматически

---

## Использование приложения

### Вкладка «Сервер»

1. Введите порт (по умолчанию **8080**)
2. Нажмите **«▶ Запустить сервер»**
3. В верхней панели появится зелёная точка — сервер работает
4. Все входящие запросы логируются в текстовое поле

**Фильтрация логов:** выберите в выпадающем списке `GET`, `POST`, `200`, `404` и т.д.

**Сохранить логи:** кнопка «💾 Сохранить логи в файл» — сохранит `logs.txt` на Рабочий стол.

### Вкладка «Клиент»

1. Введите URL (или используйте быстрые пресеты)
2. Выберите метод GET / POST
3. Для POST введите JSON в поле «Тело запроса»
4. Нажмите **«→ Отправить запрос»**
5. Ответ, статус и время отобразятся справа

**Пресеты:**
- **GET /posts** — запрос к публичному API JSONPlaceholder
- **GET /users** — список пользователей
- **POST → localhost** — отправить сообщение на свой сервер

### Вкладка «Аналитика»

- Общая статистика: всего запросов, GET/POST, мин/макс время, RPM
- Временна́я шкала: переключение между **по минутам** и **по часам**

---

## Тестирование через PowerShell

Когда сервер запущен на порту 8080, откройте ещё один терминал:

```powershell
# GET-запрос — получить статус сервера
Invoke-WebRequest -Uri "http://localhost:8080/" -Method GET | Select-Object StatusCode, Content

# POST-запрос — отправить сообщение
$body = '{"message": "Привет от PowerShell!"}'
Invoke-WebRequest -Uri "http://localhost:8080/" -Method POST `
  -Body $body -ContentType "application/json" | Select-Object StatusCode, Content
```

Или через curl (если установлен):
```bash
# GET
curl http://localhost:8080/

# POST
curl -X POST http://localhost:8080/ \
  -H "Content-Type: application/json" \
  -d '{"message": "Тест"}'
```

---

## Возможные проблемы

### «Access Denied» при запуске сервера
WPF-приложение использует `HttpListener`, которому нужны права на прослушивание порта.

**Решение 1 — запустить VS Code / терминал от администратора:**
```
Правой кнопкой на значке VS Code → "Запуск от имени администратора"
```

**Решение 2 — зарегистрировать URL (выполнить один раз от администратора):**
```powershell
netsh http add urlacl url=http://localhost:8080/ user=ВАШ_ПОЛЬЗОВАТЕЛЬ
```

Замените `ВАШ_ПОЛЬЗОВАТЕЛЬ` на своё имя пользователя Windows (например: `DESKTOP-PC\Иванов`).

### Ошибка при сборке: «Target framework is not supported»
Убедитесь что установлен **.NET 8 SDK** (не Runtime!):
```powershell
dotnet --list-sdks
# Должна быть версия 8.x.x
```

### Пакеты не устанавливаются (нет интернета)
Если NuGet недоступен, пакеты можно скачать заранее:
- Newtonsoft.Json 13.0.3
- OxyPlot.Wpf 2.1.2

И поместить в локальный кэш: `%USERPROFILE%\.nuget\packages`

---

## Структура проекта

```
HttpMonitorApp/
├── HttpMonitorApp.csproj   ← файл проекта, зависимости
├── App.xaml                ← точка входа WPF
├── App.xaml.cs
├── MainWindow.xaml         ← весь UI (3 вкладки)
└── MainWindow.xaml.cs      ← логика: сервер, клиент, аналитика
```

---

## Что реализовано

| Требование | Статус |
|---|---|
| HTTP-сервер на HttpListener | ✅ |
| GET — статус сервера | ✅ |
| POST — сохранение JSON, возврат ID | ✅ |
| Настройка порта через UI | ✅ |
| Логирование в текстовое поле | ✅ |
| Сохранение логов в файл (logs.txt) | ✅ |
| Многопоточная обработка запросов | ✅ |
| HTTP-клиент (GET + POST) | ✅ |
| Настройка URL / метода / тела через UI | ✅ |
| Отображение ответа сервера | ✅ |
| Статистика GET/POST / среднее время | ✅ |
| Минуты мин/макс времени | ✅ |
| График нагрузки (минуты / часы) | ✅ |
| Фильтрация логов по методу и статусу | ✅ |
