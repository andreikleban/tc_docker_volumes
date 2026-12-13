# Удалённые Docker-хосты по SSH — план реализации

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Корень `\\docker\` показывает узел с именем текущего ПК, пункт `Connect to remote docker...` и сохранённые соединения; внутри соединения — `containers` и `volumes` удалённого хоста.

**Architecture:** Один постоянный `ssh`-процесс на соединение (`SshSession`) выполняет команды на удалённом `sh`; `containers` идут через `docker` на удалённом хосте, `volumes` — через `sudo -n` по пути `<DockerRootDir>/volumes/<name>/_data`. Локальный Docker работает как раньше, но через тот же интерфейс `IDockerCli`. Диалог соединения — нативный Win32.

**Tech Stack:** C# / .NET 9, NativeAOT (`[UnmanagedCallersOnly]`), Win32 (`DialogBoxIndirectParamW`), `ssh.exe` (Windows OpenSSH 9.5), xUnit + FluentAssertions.

**Spec:** `docs/superpowers/specs/2026-12-12-remote-docker-design.md`

## Global Constraints

- Плагин собирается в NativeAOT; диалоги только Win32 (без WinForms/WPF).
- SSH всегда с `-o BatchMode=yes -o ConnectTimeout=5`; `StrictHostKeyChecking=accept-new` не использовать.
- Пароли не хранятся и не запрашиваются. Аутентификация по ключам и `~/.ssh/config`.
- Хранилище соединений: `%APPDATA%\tc_docker\connections.json`.
- Мультиплексирование (`ControlMaster`) не используется: на Windows OpenSSH не работает.
- Корень Docker на удалённом хосте — из `docker info --format {{.DockerRootDir}}`, не `/var/lib/docker`.
- Удаление только не рекурсивное (как в локальной версии). Перенос из тома — только копирование с сохранением источника.
- Container ↔ volume перенос вне объёма.
- Командная строка удалённого `sh` собирается только через `PosixQuote`. Пользовательские строки в команды не подставляются без кавычек.

## Review Focus

- Ключ хоста не принят / ключ недоступен → сообщение об ошибке, без зависания TC. Тест: `SshSessionTests.Execute_WhenTransportExitsBeforeMarker_ThrowsRemoteUnavailable`, `SshArgumentsTests.Build_NeverIncludesAcceptNew`.
- Имя соединения пустое, содержит `\` или совпадает с существующим → отклоняется. Тест: `ConnectionStoreTests.Validate_RejectsEmptyOrBackslashOrDuplicateName`.
- Имя тома или путь с `'`, пробелами, `$`, `;`, `..` → не выполняет лишних команд и не выходит за каталог тома. Тесты: `PosixQuoteTests.Arg_EscapesSingleQuotesAndMetacharacters`, `RemoteVolumeEndpointTests.ResolvePath_RejectsParentTraversal`.
- Обрыв SSH во время записи файла → на удалённой стороне не остаётся частично записанного файла (запись во временный файл, затем `mv -n`). Тест: `RemoteVolumeEndpointTests.WriteAll_WhenSessionDropsMidTransfer_DoesNotLeaveTarget`.
- Нет `sudo -n` / нет прав → ошибка «нужно NOPASSWD для sudo», а не пустой список. Тест: `RemoteVolumeEndpointTests.List_WhenSudoRequiresPassword_ThrowsWithHint`.

---

## File Structure

Create:
- `src/TotalCommander.DockerPlugin/Remote/RemoteConnection.cs` — модель соединения и валидация имени.
- `src/TotalCommander.DockerPlugin/Remote/ConnectionStore.cs` — JSON-хранилище.
- `src/TotalCommander.DockerPlugin/Remote/PosixQuote.cs` — экранирование аргументов для `sh`.
- `src/TotalCommander.DockerPlugin/Remote/SshArguments.cs` — сборка аргументов `ssh.exe`.
- `src/TotalCommander.DockerPlugin/Remote/SshSession.cs` — постоянная сессия и протокол маркеров.
- `src/TotalCommander.DockerPlugin/Remote/SshProcessTransport.cs` — запуск `ssh.exe` и потоки.
- `src/TotalCommander.DockerPlugin/Docker/IDockerCli.cs` — абстракция вызова `docker` (локально и удалённо).
- `src/TotalCommander.DockerPlugin/Docker/LocalDockerCli.cs` — обёртка над текущим `Console`.
- `src/TotalCommander.DockerPlugin/Docker/RemoteDockerCli.cs` — `docker` через `SshSession`.
- `src/TotalCommander.DockerPlugin/Volumes/IFileEndpoint.cs` — общий интерфейс файловых операций с томом.
- `src/TotalCommander.DockerPlugin/Volumes/LocalVolumeEndpoint.cs` — обёртка над `VolumeFileSystem`.
- `src/TotalCommander.DockerPlugin/Volumes/RemoteVolumeEndpoint.cs` — операции через `sudo -n` в `SshSession`.
- `src/TotalCommander.DockerPlugin/Remote/ConnectionDialog.cs` — Win32-диалог параметров.
- `src/TotalCommander.DockerPlugin/Remote/ConnectionFormValidator.cs` — проверка полей формы.

Modify:
- `src/TotalCommander.DockerPlugin/Commander/Docker/DockerExecutor.cs` — использует `IDockerCli` вместо `Console`.
- `src/TotalCommander.DockerPlugin/Volumes/DockerVolumeCatalog.cs` — использует `IDockerCli`; `VolumeLocation` получает `LinuxMountpoint` для удалённых томов.
- `src/TotalCommander.DockerPlugin/Volumes/VolumeLocation.cs` — поле `LinuxMountpoint`.
- `src/TotalCommander.DockerPlugin/Plugin/DockerPlugin.cs` — маршрутизация с узлом (локальный / удалённое соединение).
- `src/TotalCommander.DockerPlugin/NativeApi/Api/Api.cs` — без изменений сигнатур; при необходимости экспорт для `FsExecuteFile` (уже есть).

Tests (new, under `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/`):
- `ConnectionStoreTests.cs`, `PosixQuoteTests.cs`, `SshArgumentsTests.cs`, `SshSessionTests.cs`, `RemoteDockerCliTests.cs`, `RemoteVolumeEndpointTests.cs`, `DockerPluginRemoteRoutingTests.cs`.
Existing tests `DockerPluginRoutingTests.cs` updated for the new root layout.

---

## Interfaces (shared by tasks)

```csharp
// Remote/RemoteConnection.cs
public sealed record RemoteConnection(string Name, string Host, string? User, int Port = 22, string? IdentityFile = null);

// Remote/ConnectionStore.cs
public interface IConnectionStore
{
    IReadOnlyList<RemoteConnection> Load();
    void Save(IReadOnlyList<RemoteConnection> connections);
}

// Remote/PosixQuote.cs
public static class PosixQuote
{
    public static string Arg(string value);          // single-quote wrap, ' -> '\''
    public static string Join(IEnumerable<string> args);
}

// Remote/SshSession.cs
public sealed record SshResult(int ExitCode, byte[] Stdout, string Stderr);
public interface ISshTransport : IDisposable
{
    Stream StdIn { get; }
    Stream StdOut { get; }
    Stream StdErr { get; }
    bool HasExited { get; }
}
public interface ISshSession : IDisposable
{
    SshResult Execute(string command, byte[]? stdin = null); // throws RemoteUnavailableException
}
public sealed class SshSession : ISshSession
{
    public SshSession(Func<ISshTransport> open, TimeSpan commandTimeout);
}
public sealed class RemoteUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

// Docker/IDockerCli.cs
public interface IDockerCli
{
    string? Run(params string[] args);                   // docker-аргументы; null при ошибке (как Console.Execute сегодня)
    string? RunShell(string shellCommand, byte[]? stdin = null); // только для удалённого sh: sudo, base64 (Task 7)
}

// Volumes/IFileEndpoint.cs
public interface IFileEndpoint
{
    IEnumerable<Entry> List(string absoluteDirectory);
    Stream OpenRead(string absolutePath);
    void WriteAll(string absolutePath, Stream content, bool overwrite);  // temp + mv
    void CreateDirectory(string absolutePath);
    void DeleteFile(string absolutePath);
    void DeleteDirectory(string absolutePath);       // non-recursive
    CopyResult Rename(string source, string destination, bool overwrite);
}
```

---

### Task 1: Модель соединения и хранилище

**Files:**
- Create: `src/TotalCommander.DockerPlugin/Remote/RemoteConnection.cs`, `src/TotalCommander.DockerPlugin/Remote/ConnectionStore.cs`
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/ConnectionStoreTests.cs`

**Interfaces:**
- Consumes: нет.
- Produces: `RemoteConnection`, `IConnectionStore`, `ConnectionStore(string filePath)` (JSON, `System.Text.Json`, source-generated context для NativeAOT).

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Save_then_Load_roundtrips_all_fields()
{
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
    var store = new ConnectionStore(path);
    var items = new[] { new RemoteConnection("prod", "by01-docker38", "kleban", 2222, @"C:\keys\id") };

    store.Save(items);

    store.Load().Should().BeEquivalentTo(items);
}

[Theory]
[InlineData("")]
[InlineData("   ")]
[InlineData(@"bad\name")]
public void Validate_RejectsEmptyOrBackslashName(string name)
{
    ConnectionStore.ValidateName(name, existing: []).Should().NotBeNull();
}

[Fact]
public void Validate_RejectsDuplicateNameCaseInsensitively()
{
    ConnectionStore.ValidateName("PROD", existing: [new RemoteConnection("prod", "h", null)]).Should().NotBeNull();
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~ConnectionStoreTests`
Expected: FAIL — `ConnectionStore` не определён.

- [ ] **Step 3: Implement `RemoteConnection`, `IConnectionStore`, `ConnectionStore`**

`ValidateName(string name, IReadOnlyList<RemoteConnection> existing) -> string?` (null = ok). Файл создаётся при первом `Save`; при отсутствии файла `Load` возвращает пустой список; при битом JSON — пустой список и запись в лог (не исключение). Путь по умолчанию: `%APPDATA%\tc_docker\connections.json`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~ConnectionStoreTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Remote/RemoteConnection.cs src/TotalCommander.DockerPlugin/Remote/ConnectionStore.cs tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/ConnectionStoreTests.cs
git commit -m "feat(remote): connection model and JSON store"
```

---

### Task 2: Экранирование для удалённого `sh`

**Files:**
- Create: `src/TotalCommander.DockerPlugin/Remote/PosixQuote.cs`
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/PosixQuoteTests.cs`

**Interfaces:**
- Consumes: нет.
- Produces: `PosixQuote.Arg`, `PosixQuote.Join` (см. раздел Interfaces).

- [ ] **Step 1: Write the failing test**

```csharp
[Theory]
[InlineData("plain", "'plain'")]
[InlineData("it's", @"'it'\''s'")]
[InlineData("$HOME", "'$HOME'")]
[InlineData("a;rm -rf /", "'a;rm -rf /'")]
[InlineData("", "''")]
public void Arg_QuotesForPosixShell(string input, string expected) =>
    PosixQuote.Arg(input).Should().Be(expected);

[Fact]
public void Join_SeparatesArgsWithSpaces() =>
    PosixQuote.Join(["docker", "volume", "ls"]).Should().Be("'docker' 'volume' 'ls'");
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~PosixQuoteTests`
Expected: FAIL — `PosixQuote` не определён.

- [ ] **Step 3: Implement `PosixQuote`**

`Arg`: `"'" + value.Replace("'", @"'\''") + "'"`. Newline внутри значения допустим (одинарные кавычки его сохраняют).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~PosixQuoteTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Remote/PosixQuote.cs tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/PosixQuoteTests.cs
git commit -m "feat(remote): posix shell argument quoting"
```

---

### Task 3: Аргументы `ssh.exe`

**Files:**
- Create: `src/TotalCommander.DockerPlugin/Remote/SshArguments.cs`
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/SshArgumentsTests.cs`

**Interfaces:**
- Consumes: `RemoteConnection` (Task 1), `PosixQuote` (Task 2).
- Produces: `SshArguments.Build(RemoteConnection c) -> string` — строка аргументов для `ssh.exe`, которая заканчивается на `-T <target> sh -s`... (см. тест).

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Build_AddsBatchModeTimeoutAndNoTty()
{
    var args = SshArguments.Build(new RemoteConnection("p", "by01-docker38", null));

    args.Should().Contain("-o BatchMode=yes");
    args.Should().Contain("-o ConnectTimeout=5");
    args.Should().Contain("-T");
    args.Should().EndWith("by01-docker38 sh");
}

[Fact]
public void Build_NeverIncludesAcceptNew()
{
    SshArguments.Build(new RemoteConnection("p", "h", null)).Should().NotContain("accept-new");
}

[Fact]
public void Build_AddsPortAndIdentityAndUserWhenSet()
{
    var args = SshArguments.Build(new RemoteConnection("p", "h", "kleban", 2222, @"C:\k\id"));

    args.Should().Contain("-p 2222");
    args.Should().Contain("-i \"C:\\k\\id\"");
    args.Should().EndWith("kleban@h sh");
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~SshArgumentsTests`
Expected: FAIL — `SshArguments` не определён.

- [ ] **Step 3: Implement `SshArguments.Build`**

Порядок: `-T -o BatchMode=yes -o ConnectTimeout=5 -o ServerAliveInterval=15 [-p N] [-i "path"] [user@]host sh`. Если `Host` — алиас из `~/.ssh/config`, `User` и `Port` не добавляются, если не заданы явно. `sh` без `-s`: команды подаются через stdin.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~SshArgumentsTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Remote/SshArguments.cs tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/SshArgumentsTests.cs
git commit -m "feat(remote): ssh.exe argument builder"
```

---

### Task 4: Постоянная сессия и протокол маркеров

**Files:**
- Create: `src/TotalCommander.DockerPlugin/Remote/SshSession.cs`, `src/TotalCommander.DockerPlugin/Remote/SshProcessTransport.cs`
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/SshSessionTests.cs`

**Interfaces:**
- Consumes: `SshArguments` (Task 3).
- Produces: `ISshTransport`, `SshSession`, `SshResult`, `RemoteUnavailableException` (см. раздел Interfaces).

Протокол: для каждой команды в stdin уходит строка
`{ <command>; } </dev/stdin-or-null` + `__rc=$?; printf '\n%s%s\n' '<MARK>' "$__rc"; printf '%s\n' '<MARK>' >&2`, где `<MARK>` — новый GUID на каждую команду.
Чтение stdout до строки `<MARK><rc>`, stderr — до строки `<MARK>`. Stdout читается как байты; маркер ищется в байтах. Stdin для команды (`byte[]`) передаётся через `base64 -d` в той же строке, чтобы не смешивать с протоколом.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Execute_ReturnsExitCodeAndBinaryStdout()
{
    var transport = FakeTransport.Responding(stdout: [0x00, 0xFF, 0x0A], exitCode: 0);
    using var session = new SshSession(() => transport, TimeSpan.FromSeconds(5));

    var result = session.Execute("cat x");

    result.ExitCode.Should().Be(0);
    result.Stdout.Should().Equal(0x00, 0xFF, 0x0A);
}

[Fact]
public void Execute_WhenTransportExitsBeforeMarker_ThrowsRemoteUnavailable()
{
    var transport = FakeTransport.ExitsImmediately();
    using var session = new SshSession(() => transport, TimeSpan.FromSeconds(5));

    var act = () => session.Execute("ls");

    act.Should().Throw<RemoteUnavailableException>();
}

[Fact]
public void Execute_AfterDrop_ReopensTransportOnNextCall()
{
    var opened = 0;
    using var session = new SshSession(() => { opened++; return FakeTransport.ExitsImmediately(); }, TimeSpan.FromSeconds(5));
    Assert.Throws<RemoteUnavailableException>(() => session.Execute("a"));
    Assert.Throws<RemoteUnavailableException>(() => session.Execute("b"));

    opened.Should().Be(2);
}
```

`FakeTransport` — тестовый двойник `ISshTransport` с `MemoryStream`/`PipeStream`; `Responding(...)` сам отвечает правильным маркером, читая команду из `StdIn`.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~SshSessionTests`
Expected: FAIL — `SshSession` не определён.

- [ ] **Step 3: Implement `SshSession` and `SshProcessTransport`**

- `SshSession` держит один `ISshTransport`; при `HasExited` или ошибке записи/чтения закрывает его и бросает `RemoteUnavailableException`; следующий `Execute` переоткрывает транспорт.
- Таймаут на команду (`commandTimeout`): по истечении — закрыть транспорт и бросить `RemoteUnavailableException("timeout")`.
- `SshProcessTransport` запускает `ssh.exe` (`Process`, `RedirectStandardInput/Output/Error`, `CreateNoWindow = true`, `UseShellExecute = false`) с аргументами из `SshArguments.Build`.
- Stdout и stderr читаются параллельно (две задачи), иначе переполнение буфера может заблокировать `ssh`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~SshSessionTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Remote/SshSession.cs src/TotalCommander.DockerPlugin/Remote/SshProcessTransport.cs tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/SshSessionTests.cs
git commit -m "feat(remote): persistent ssh session with marker protocol"
```

---

### Task 5: `IDockerCli` — локальный и удалённый

**Files:**
- Create: `src/TotalCommander.DockerPlugin/Docker/IDockerCli.cs`, `src/TotalCommander.DockerPlugin/Docker/LocalDockerCli.cs`, `src/TotalCommander.DockerPlugin/Docker/RemoteDockerCli.cs`
- Modify: `src/TotalCommander.DockerPlugin/Commander/Docker/DockerExecutor.cs`, `src/TotalCommander.DockerPlugin/Volumes/DockerVolumeCatalog.cs` — принимают `IDockerCli` через конструктор (параметр по умолчанию — `LocalDockerCli`).
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/RemoteDockerCliTests.cs`

**Interfaces:**
- Consumes: `SshSession` (Task 4), `PosixQuote` (Task 2).
- Produces: `IDockerCli` (см. раздел Interfaces). `RemoteDockerCli(SshSession session)`.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Run_QuotesDockerArgsAndSendsThemToRemoteSh()
{
    var session = new RecordingSession(); // SshSession-обёртка, пишет команду и отдаёт rc=0
    var cli = new RemoteDockerCli(session);

    cli.Run("volume", "ls", "--format", "{{.Name}}|{{.Mountpoint}}");

    session.LastCommand.Should().Be("'docker' 'volume' 'ls' '--format' '{{.Name}}|{{.Mountpoint}}'");
}

[Fact]
public void Run_ReturnsNullWhenExitCodeIsNonZero()
{
    var cli = new RemoteDockerCli(RecordingSession.Failing());

    cli.Run("ps").Should().BeNull();
}
```

Сделать `SshSession` мокаемым через интерфейс `ISshSession` (`SshResult Execute(string, byte[]?)`), тогда `RecordingSession` — простой двойник.

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~RemoteDockerCliTests`
Expected: FAIL — `RemoteDockerCli` не определён.

- [ ] **Step 3: Implement**

- `LocalDockerCli.Run(args)` → `_console.Execute(args)` (как сейчас).
- `RemoteDockerCli.Run(args)` → `session.Execute(PosixQuote.Join(["docker", ...args]))`; при `ExitCode != 0` возвращает `null`, stderr пишется в лог.
- Второй метод `Run(string shellCommand, byte[]? stdin)` даёт доступ к `sh` для Task 7 (пользователь `sudo -n`, `base64`).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests`
Expected: PASS (включая существующие `DockerVolumeCatalogTests` и `DockerPluginRoutingTests`).

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Docker src/TotalCommander.DockerPlugin/Commander/Docker/DockerExecutor.cs src/TotalCommander.DockerPlugin/Volumes/DockerVolumeCatalog.cs tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/RemoteDockerCliTests.cs
git commit -m "refactor(docker): IDockerCli with local and remote implementations"
```

---

### Task 6: Тома удалённого хоста — список и корень Docker

**Files:**
- Modify: `src/TotalCommander.DockerPlugin/Volumes/VolumeLocation.cs` (поле `LinuxMountpoint`), `src/TotalCommander.DockerPlugin/Volumes/DockerVolumeCatalog.cs`, `src/TotalCommander.DockerPlugin/Volumes/VolumePathMapper.cs` (без изменений поведения для локального пути)
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/RemoteVolumeCatalogTests.cs`

**Interfaces:**
- Consumes: `IDockerCli` (Task 5).
- Produces: `DockerVolumeCatalog(IDockerCli cli, string? dockerRoot)`; для удалённого хоста `VolumeLocation.WindowsPath` пустой, `LinuxMountpoint` = `<DockerRoot>/volumes/<name>/_data` (берётся из `Mountpoint` команды `volume ls`). `DockerRoot` получается отдельным вызовом `docker info --format {{.DockerRootDir}}` при первом открытии соединения.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Remote_List_KeepsLinuxMountpointAndSkipsWindowsMapping()
{
    var cli = new FakeCli(volumeLs: "pgdata|/srv/docker/volumes/pgdata/_data\n");
    var catalog = new DockerVolumeCatalog(cli, dockerRoot: "/srv/docker");

    var volume = catalog.List().Single();

    volume.Name.Should().Be("pgdata");
    volume.LinuxMountpoint.Should().Be("/srv/docker/volumes/pgdata/_data");
}

[Fact]
public void Remote_List_SkipsMountpointOutsideDockerRoot()
{
    var cli = new FakeCli(volumeLs: "x|/elsewhere/x/_data\n");
    new DockerVolumeCatalog(cli, dockerRoot: "/srv/docker").List().Should().BeEmpty();
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~RemoteVolumeCatalogTests`
Expected: FAIL.

- [ ] **Step 3: Implement**

`VolumeLocation` получает `string? LinuxMountpoint = null`. Для локального варианта поведение не меняется. Для удалённого — проверка префикса `<dockerRoot>/volumes/`, иначе том пропускается с записью в лог.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Volumes tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/RemoteVolumeCatalogTests.cs
git commit -m "feat(remote): volume catalog for remote docker root"
```

---

### Task 7: `IFileEndpoint` и удалённый том через `sudo -n`

**Files:**
- Create: `src/TotalCommander.DockerPlugin/Volumes/IFileEndpoint.cs`, `src/TotalCommander.DockerPlugin/Volumes/LocalVolumeEndpoint.cs`, `src/TotalCommander.DockerPlugin/Volumes/RemoteVolumeEndpoint.cs`
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/RemoteVolumeEndpointTests.cs`

**Interfaces:**
- Consumes: `ISshSession` (Task 5), `PosixQuote` (Task 2), `VolumeFileSystem` (существующий).
- Produces: `IFileEndpoint` (см. раздел Interfaces), `LocalVolumeEndpoint(VolumeFileSystem)`, `RemoteVolumeEndpoint(ISshSession, string absoluteRoot)`.

Команды на удалённом хосте (все через `sudo -n`):
- список: `find <dir> -mindepth 1 -maxdepth 1 -printf '%y\t%s\t%f\0'`;
- чтение: `base64 <path>` (ответ декодируется локально, потоком);
- запись: `sudo -n sh -c 'base64 -d > "$1.tc-tmp" && mv -n "$1.tc-tmp" "$1"' -- <path>` с stdin из base64; при ошибке временный файл удаляется;
- `mkdir`, `rm` (без `-r`), `rmdir`, `mv -n`.

Все пути проходят `ResolvePath(relative)`: нормализация, запрет `..`, абсолютный путь должен начинаться с `absoluteRoot + "/"`.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void List_ParsesFindOutputWithNulSeparator()
{
    var session = new FakeSession("d\t0\tsub\0f\t12\tREADME\0");
    var endpoint = new RemoteVolumeEndpoint(session, "/srv/docker/volumes/pgdata/_data");

    var entries = endpoint.List("/srv/docker/volumes/pgdata/_data").ToList();

    entries.Select(e => e.Name).Should().Equal("sub", "README");
}

[Fact]
public void ResolvePath_RejectsParentTraversal()
{
    var endpoint = new RemoteVolumeEndpoint(new FakeSession(""), "/srv/docker/volumes/v/_data");

    var act = () => endpoint.DeleteFile("/srv/docker/volumes/v/_data/../../../etc/passwd");

    act.Should().Throw<ArgumentException>();
}

[Fact]
public void List_WhenSudoRequiresPassword_ThrowsWithHint()
{
    var session = new FakeSession(stderr: "sudo: a password is required", exitCode: 1);
    var endpoint = new RemoteVolumeEndpoint(session, "/srv/docker/volumes/v/_data");

    var act = () => endpoint.List("/srv/docker/volumes/v/_data").ToList();

    act.Should().Throw<RemoteVolumeException>().WithMessage("*NOPASSWD*");
}

[Fact]
public void WriteAll_WhenSessionDropsMidTransfer_DoesNotLeaveTarget()
{
    var session = FakeSession.DropsOn("base64 -d");
    var endpoint = new RemoteVolumeEndpoint(session, "/srv/docker/volumes/v/_data");

    Assert.Throws<RemoteUnavailableException>(() =>
        endpoint.WriteAll("/srv/docker/volumes/v/_data/a.txt", new MemoryStream([1, 2, 3]), overwrite: false));

    session.TargetCreated.Should().BeFalse();
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~RemoteVolumeEndpointTests`
Expected: FAIL.

- [ ] **Step 3: Implement**

- `LocalVolumeEndpoint` делегирует `VolumeFileSystem` (по сигнатурам интерфейса; `WriteAll` — `File.Create` во временный файл и `File.Move`).
- `RemoteVolumeEndpoint`: `ResolvePath` → `PosixQuote.Arg` для каждого аргумента; `RemoteVolumeException` (наследник `Exception`) с подсказкой при `password is required`.
- `WriteAll`: stdin через `base64` (кодирование потоком, блоками по 256 KiB); временный файл `*.tc-tmp` удаляется при ошибке.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~RemoteVolumeEndpointTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Volumes tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/RemoteVolumeEndpointTests.cs
git commit -m "feat(remote): file endpoint for volumes via sudo -n"
```

---

### Task 8: Диалог `Connect to remote docker...`

**Files:**
- Create: `src/TotalCommander.DockerPlugin/Remote/ConnectionDialog.cs`, `src/TotalCommander.DockerPlugin/Remote/ConnectionFormValidator.cs`
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/ConnectionFormValidatorTests.cs`

**Interfaces:**
- Consumes: `RemoteConnection`, `ConnectionStore.ValidateName` (Task 1), `SshArguments` (Task 3).
- Produces: `ConnectionDialog.Show(IntPtr owner, RemoteConnection? existing) -> RemoteConnection?` (null = отмена); `ConnectionFormValidator.Validate(ConnectionForm form, IReadOnlyList<RemoteConnection> existing) -> IReadOnlyList<string>` (пустой список = ок).

Поля: Name, Host (или алиас), User (необязательно), Port (по умолчанию 22), IdentityFile (необязательно, с кнопкой «Обзор»). Кнопки: `Test`, `Save`, `Cancel`. `Test` вызывает `ssh -o BatchMode=yes ... docker version` в фоне и показывает результат в статусной строке.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Validate_RequiresHost()
{
    var errors = ConnectionFormValidator.Validate(new ConnectionForm("prod", "", "", "22", ""), existing: []);
    errors.Should().Contain(e => e.Contains("Host"));
}

[Fact]
public void Validate_RejectsPortOutOfRange()
{
    ConnectionFormValidator.Validate(new ConnectionForm("p", "h", "", "70000", ""), existing: [])
        .Should().Contain(e => e.Contains("Port"));
}

[Fact]
public void Validate_AcceptsValidForm()
{
    ConnectionFormValidator.Validate(new ConnectionForm("p", "by01-docker38", "", "22", ""), existing: [])
        .Should().BeEmpty();
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~ConnectionFormValidatorTests`
Expected: FAIL.

- [ ] **Step 3: Implement**

- Валидатор — чистая функция без Win32 (покрыт тестами).
- `ConnectionDialog` — `DialogBoxIndirectParamW` с `DLGTEMPLATE`, собранным в памяти; процедура диалога обрабатывает `WM_COMMAND` и возвращает значения через структуру состояния. Ручная проверка по чек-листу в Task 10.
- `Test` и `Save` выполняются в фоне, UI не блокируется.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~ConnectionFormValidatorTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Remote/ConnectionDialog.cs src/TotalCommander.DockerPlugin/Remote/ConnectionFormValidator.cs tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/ConnectionFormValidatorTests.cs
git commit -m "feat(remote): connection dialog and form validation"
```

---

### Task 9: Новый корень и маршрутизация по узлам

**Files:**
- Modify: `src/TotalCommander.DockerPlugin/Plugin/DockerPlugin.cs`
- Modify: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/DockerPluginRoutingTests.cs` (пути `\containers\...` → `\<узел>\containers\...`)
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/DockerPluginRemoteRoutingTests.cs`

**Interfaces:**
- Consumes: `IConnectionStore` (Task 1), `IDockerCli` (Task 5), `IFileEndpoint` (Task 7), `ConnectionDialog` (Task 8).
- Produces: в корне — `<MachineName>` (папка, `Environment.MachineName`), `Connect to remote docker...` (файловая запись; Enter → `ExecuteFile` → диалог), по одной папке на сохранённое соединение. Внутри узла — `containers` и `volumes`.

Решение: `Connect to remote docker...` — запись файлового типа, а не папка, чтобы Enter вызывал `FsExecuteFile` (диалог), а не список каталога. Это моё решение; проверить в TC на этапе Task 10.

Внутренняя структура путей: `<Node>\<Area>\<rest>`. Узел без `Node`-сегмента (старый формат `\containers\...`) не поддерживается — плагин показывает локальный узел по умолчанию.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Root_ListsLocalMachineConnectFileAndSavedConnections()
{
    var plugin = Build(store: new FakeStore(new RemoteConnection("prod", "h", null)));

    plugin.EnumerateEntries("\\").Select(e => e.Name)
        .Should().Equal(Environment.MachineName, "Connect to remote docker...", "prod");
}

[Fact]
public void Node_ListsContainersAndVolumesFolders()
{
    var plugin = Build();

    plugin.EnumerateEntries($"\\{Environment.MachineName}").Select(e => e.Name)
        .Should().Equal("containers", "volumes");
}

[Fact]
public void ExecuteConnectItem_ShowsDialogAndSavesConnection()
{
    var dialog = new FakeDialog(returns: new RemoteConnection("new", "h", null));
    var store = new FakeStore();
    var plugin = Build(store: store, dialog: dialog);

    plugin.Execute("\\Connect to remote docker...", "open");

    store.Saved.Should().ContainSingle(c => c.Name == "new");
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~DockerPluginRemoteRoutingTests`
Expected: FAIL.

- [ ] **Step 3: Implement**

- Конструктор принимает `IConnectionStore`, `IEndpointFactory` (создаёт `IDockerCli`/`IFileEndpoint` по имени узла), `IConnectionDialog`.
- `SplitNode(path)` → `(node, area, rest)`; существующие `SplitArea` / `IsVolumePath` / `ContainerPath` работают внутри узла.
- Локальный узел использует `LocalDockerCli` и `LocalVolumeEndpoint`; удалённый — `RemoteDockerCli` и `RemoteVolumeEndpoint`. `SshSession` на узел создаётся лениво и кэшируется до выгрузки плагина.
- `ExtractIcon`: узел соединения — `IconLoader.GetContainersFolderIcon`; `Connect to remote docker...` — `IconLoader.GetContainerIcon(active: false)`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests`
Expected: PASS (все существующие тесты обновлены под новые пути).

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin/Plugin/DockerPlugin.cs tests/TotalCommander.Plugin.UnitTests/DockerPlugin
git commit -m "feat(remote): node-based root with connect item and saved connections"
```

---

### Task 10: Удалённые `containers` и копирование между узлами

**Files:**
- Modify: `src/TotalCommander.DockerPlugin/Commander/Docker/DockerExecutor.cs` (работает через `IDockerCli`; для удалённых контейнеров файлы передаются через `docker exec -i ... base64`)
- Modify: `src/TotalCommander.DockerPlugin/Plugin/DockerPlugin.cs` (копирование local ↔ remote volume через `IFileEndpoint.OpenRead`/`WriteAll`)
- Test: `tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/CrossNodeCopyTests.cs`

**Interfaces:**
- Consumes: `IFileEndpoint` (Task 7), `IDockerCli` (Task 5), `DockerPlugin` (Task 9).
- Produces: копирование файла и каталога local ↔ remote volume: файл — потоком; каталог — рекурсивный обход через `List`, создание каталогов через `CreateDirectory`.

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void CopyLocalFileToRemoteVolume_StreamsContentThroughWriteAll()
{
    var remote = new FakeEndpoint();
    var copier = new VolumeCopier(remote);

    var result = copier.CopyIn(localSource: TempFile("hello"), remoteDestination: "/srv/docker/volumes/v/_data/a.txt", overwrite: false);

    result.Should().Be(CopyResult.Success);
    remote.WrittenContent("/srv/docker/volumes/v/_data/a.txt").Should().Equal("hello"u8.ToArray());
}

[Fact]
public void CopyRemoteDirectory_RecursesThroughList()
{
    var remote = FakeEndpoint.WithTree("/r/sub/a.txt", "/r/sub/nested/b.txt");
    var copier = new VolumeCopier(remote);

    copier.CopyOut("/r/sub", localDestination: TempDir());

    remote.ListedDirectories.Should().Contain("/r/sub/nested");
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests --filter FullyQualifiedName~CrossNodeCopyTests`
Expected: FAIL.

- [ ] **Step 3: Implement**

- `VolumeCopier` (новый класс) реализует рекурсию и потоковую передачу; используется `DockerPlugin.Copy/Move` для случаев local↔volume на любом узле.
- Для удалённых контейнеров: `Open` и `Copy` через `docker exec <c> base64 <path>` в сессии (лимит 10 MiB на файл; больше — понятная ошибка).
- Перенос из удалённого тома (`Move`) — только копирование, источник не удаляется (как в локальной версии).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/TotalCommander.Plugin.UnitTests`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/TotalCommander.DockerPlugin tests/TotalCommander.Plugin.UnitTests/DockerPlugin/Remote/CrossNodeCopyTests.cs
git commit -m "feat(remote): cross-node copy and remote container file access"
```

---

### Task 11: Сборка и ручная проверка на `by01-docker38`

**Files:**
- Modify: `docs/superpowers/plans/2026-12-13-remote-docker.md` (отметить результаты в чек-листе ниже)

**Interfaces:**
- Consumes: всё из Tasks 1–10.
- Produces: собранный `docker.wfx64` через GitHub Actions; результаты ручной проверки.

- [ ] **Step 1: Push and build**

Run: `git push origin feature/volumes`
Expected: GitHub Actions собирает артефакт (`dotnet-desktop.yml`), юнит-тесты зелёные.

- [ ] **Step 2: Manual checklist (пользователь создаёт тестовые данные на сервере)**

- [ ] Корень: `<ПК>`, `Connect to remote docker...`, сохранённые соединения.
- [ ] Новое соединение `by01` с алиасом `autotor` → `Test` возвращает версию Docker.
- [ ] В узле `by01`: `containers` и `volumes` открываются.
- [ ] Том с файлом: открыть файл, скопировать на ПК, скопировать обратно, создать каталог, переименовать, удалить файл, удалить пустой каталог.
- [ ] Удаление непустого каталога на удалённом томе отказано (не рекурсивно).
- [ ] Выключить сеть / прервать `ssh` → TC не зависает, сообщение об ошибке, следующая операция переподключается.
- [ ] Неверный алиас → понятная ошибка, а не зависание.
- [ ] Ключ хоста не принят (для нового хоста) → понятная ошибка с подсказкой.

- [ ] **Step 3: Commit results**

```bash
git add docs/superpowers/plans/2026-12-13-remote-docker.md
git commit -m "docs: manual verification results for remote docker"
```
