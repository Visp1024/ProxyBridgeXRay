# Multiple XRay Tunnels Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Хранить список VLESS+REALITY туннелей (по одному на страну), запускать их одновременно и независимо, и давать правилам прокси целиться в каждый туннель по имени.

**Architecture:** Процесс xray на туннель (`XRayService` остаётся сервисом одного процесса, сверху `XRayTunnelManager`). Вся логика без UI и без ядра (миграция настроек, выделение портов, имена, операции над `.pbprofile`) — чистые статические функции в `XRayTunnelLogic`, покрытые тестами в существующем `ProfileLogic.Tests`. `MainWindowViewModel` держит словарь «туннель → id прокси-записи» вместо одного `_xRayManagedConfigId`.

**Tech Stack:** C# / .NET 10, Avalonia (compiled bindings), System.Text.Json source generators, resx-локализация (en/ru/zh, `Resources.Designer.cs` поддерживается вручную), plain-assert тест-раннер `Windows/tests/ProfileLogic.Tests`.

**Spec:** `docs/superpowers/specs/2026-12-16-multi-xray-tunnels-design.md`

## Global Constraints

- Протокол туннеля — только VLESS+REALITY (как сейчас); никаких VMess/Trojan/SS, failover, подписок.
- Список туннелей глобальный (в `settings.json`), не в профиле. Формат `.pbprofile` не меняется.
- Имя туннеля в правилах: ровно `XRay · <Name> (:<LocalPort>)`.
- Порты по умолчанию для новых туннелей: первая свободная пара начиная с `10808/10809`, шаг 2.
- Связь туннель ↔ прокси-запись: запись `SOCKS5 127.0.0.1:<LocalPort>`.
- `AppSettings.XRay` не обнуляется: при каждом сохранении = копия первого туннеля (+ `XRayPath`) — для отката на 4.1.x.
- Падение одного туннеля / ошибка его старта не влияет на остальные; автоперезапуска нет.
- Строки UI — через `Loc`/resx; en и ru переведены, в zh — английский текст.
- Сборка: `dotnet build Windows/gui/ProxyBridge.GUI.csproj -c Debug` без новых warnings-ошибок; тесты: `dotnet run --project Windows/tests/ProfileLogic.Tests` → `All tests passed.`

## Review Focus

1. Обновление с 4.1.1: `settings.json` с одним `XRay` (порт 10808, `AutoStartXRay=true`) и профили с правилами на `127.0.0.1:10808` → после запуска один туннель, правила идут через него, автостарт срабатывает. Тест — Task 1 (`Migrate_*`), ручная проверка — Task 8.
2. Порт нового/редактируемого туннеля совпадает с портом другого туннеля, с собственным HTTP-портом или с портом прокси-записи `127.0.0.1:<p>` в любом профиле → ошибка валидации, а не тихий захват чужих правил. Тест — Task 2 (`ValidatePorts_*`).
3. `vless://…#%F0%9F%87%A9%F0%9F%87%AA%20Germany` (URL-encoded эмодзи/пробел) и ссылка без фрагмента → имя декодировано / взято из SNI, затем адреса. Тест — Task 2 (`NameFromVless_*`).
4. Смена профиля при двух запущенных туннелях, когда в новом профиле уже есть запись на порт одного из них → запись переиспользуется (без дубликата), для второго — создаётся. Ручная проверка — Task 5 step «manual».
5. Автостарт трёх туннелей, где порт второго занят чужим процессом → первый и третий работают, второй «упал» с понятным логом. Ручная проверка — Task 5 step «manual».

---

## File Structure

| Файл | Ответственность |
|---|---|
| Create `Windows/gui/Services/XRayTunnelConfig.cs` | `XRayTunnelConfig : XRayConfig` (+`Id`, `Name`) |
| Create `Windows/gui/Services/XRayTunnelLogic.cs` | Чистые функции: миграция, зеркало, порты, имена, операции над профилями |
| Create `Windows/gui/Services/XRayTunnelManager.cs` | Словарь `tunnelId → XRayService`, события |
| Modify `Windows/gui/Services/XRayService.cs` | Per-tunnel конфиг-файл, префикс логов, внешний путь к бинарю |
| Modify `Windows/gui/Services/SettingsService.cs` | `AppSettings.XRayTunnels`, `XRayPath`, json-контекст |
| Modify `Windows/gui/ViewModels/MainWindowViewModel.cs` | Туннели, прокси-записи, статус, автостарт, резолвер имён |
| Create `Windows/gui/ViewModels/XRayTunnelsViewModel.cs` + `Views/XRayTunnelsWindow.axaml(.cs)` | Окно-список |
| Modify `Windows/gui/ViewModels/XRaySettingsViewModel.cs` + `Views/XRaySettingsWindow.axaml(.cs)` | Поле «Название», без пути к xray, валидация портов через колбэк |
| Create `Windows/gui/ViewModels/XRayTunnelDeleteViewModel.cs` + `Views/XRayTunnelDeleteWindow.axaml(.cs)` | Диалог удаления туннеля с правилами |
| Modify `Windows/gui/Views/MainWindow.axaml` | Меню XRay, строка статуса + tooltip |
| Modify `Windows/gui/Resources/Resources{,.ru,.zh}.resx`, `Resources.Designer.cs`, `Services/Loc.cs` | Строки |
| Modify `Windows/tests/ProfileLogic.Tests/{ProfileLogic.Tests.csproj,Program.cs}` | Подключить новые файлы, тесты |
| Modify `README.md` | Пункт про несколько туннелей (en + ru) |

---

### Task 1: Модель туннеля, миграция и зеркало для отката

**Files:**
- Create: `Windows/gui/Services/XRayTunnelConfig.cs`
- Create: `Windows/gui/Services/XRayTunnelLogic.cs`
- Modify: `Windows/gui/Services/SettingsService.cs:8-12,130-136`
- Modify: `Windows/tests/ProfileLogic.Tests/ProfileLogic.Tests.csproj`, `Windows/tests/ProfileLogic.Tests/Program.cs`

**Interfaces:**
- Produces:
  - `public class XRayTunnelConfig : XRayConfig { string Id = Guid.NewGuid().ToString("N"); string Name = ""; XRayTunnelConfig Clone(); }`
  - `AppSettings.XRayTunnels: List<XRayTunnelConfig>` (default empty), `AppSettings.XRayPath: string` (default `""`), `AppSettings.XRay: XRayConfig?` (оставлено, nullable).
  - `public static class XRayTunnelLogic` с:
    - `bool Migrate(AppSettings s)` — true, если что-то изменилось.
    - `void MirrorLegacy(AppSettings s)` — пишет `s.XRay` из `s.XRayTunnels[0]` (+`XRayPath = s.XRayPath`); при пустом списке — `s.XRay = null`.

- [ ] **Step 1: Подключить к тестам** `XRayConfig.cs`, `XRayTunnelConfig.cs`, `XRayTunnelLogic.cs`, `SettingsService.cs` через `<Compile Include="..\..\gui\Services\…" />`. Если `SettingsService.cs` не собирается под `net10.0` (не-windows TFM), вынести `AppSettings` в отдельный `Windows/gui/Services/AppSettings.cs` и подключить его вместо `SettingsService.cs`.

- [ ] **Step 2: Написать падающие тесты** в `Program.cs` (секция `Console.WriteLine("XRayTunnelLogic.Migrate")`):

```csharp
{   // Migrate_LegacySingleXRay_BecomesOneTunnel
    var s = new AppSettings { XRay = new XRayConfig { ServerAddress = "de.example.com", Sni = "www.microsoft.com",
        LocalPort = "10808", HttpPort = "10809", AutoStartXRay = true, XRayPath = @"C:\x\xray.exe", XudpProxyUDP443 = "skip" } };
    Check(XRayTunnelLogic.Migrate(s), "migrate reports change");
    Check(s.XRayTunnels.Count == 1, "one tunnel created");
    var t = s.XRayTunnels[0];
    Check(t.Name == "www.microsoft.com", "name from SNI");
    Check(t.LocalPort == "10808" && t.HttpPort == "10809", "ports kept");
    Check(t.AutoStartXRay && t.XudpProxyUDP443 == "skip", "autostart and xudp kept");
    Check(s.XRayPath == @"C:\x\xray.exe", "xray path moved to app level");
    Check(!string.IsNullOrEmpty(t.Id), "tunnel has id");
}
{   // Migrate_LegacyWithoutSni_NameFromAddress
    var s = new AppSettings { XRay = new XRayConfig { ServerAddress = "1.2.3.4" } };
    XRayTunnelLogic.Migrate(s);
    Check(s.XRayTunnels[0].Name == "1.2.3.4", "name falls back to address");
}
{   // Migrate_EmptyLegacy_NoTunnel
    var s = new AppSettings { XRay = new XRayConfig() };
    Check(!XRayTunnelLogic.Migrate(s) && s.XRayTunnels.Count == 0, "empty legacy config creates nothing");
}
{   // Migrate_AlreadyMigrated_Untouched
    var s = new AppSettings { XRay = new XRayConfig { ServerAddress = "x" } };
    s.XRayTunnels.Add(new XRayTunnelConfig { Name = "DE", ServerAddress = "de" });
    Check(!XRayTunnelLogic.Migrate(s) && s.XRayTunnels.Count == 1 && s.XRayTunnels[0].Name == "DE", "existing list wins");
}
{   // MirrorLegacy_WritesFirstTunnel
    var s = new AppSettings { XRayPath = @"C:\x\xray.exe" };
    s.XRayTunnels.Add(new XRayTunnelConfig { Name = "DE", ServerAddress = "de", LocalPort = "10810" });
    s.XRayTunnels.Add(new XRayTunnelConfig { Name = "US", ServerAddress = "us" });
    XRayTunnelLogic.MirrorLegacy(s);
    Check(s.XRay!.ServerAddress == "de" && s.XRay.LocalPort == "10810" && s.XRay.XRayPath == @"C:\x\xray.exe", "legacy mirror = first tunnel");
    Check(s.XRay.GetType() == typeof(XRayConfig), "mirror is a plain XRayConfig");
}
{   // Json_RoundTrip_KeepsTunnels
    var s = new AppSettings(); s.XRayTunnels.Add(new XRayTunnelConfig { Id = "abc", Name = "DE" });
    var json = System.Text.Json.JsonSerializer.Serialize(s, AppSettingsContext.Default.AppSettings);
    var back = System.Text.Json.JsonSerializer.Deserialize(json, AppSettingsContext.Default.AppSettings)!;
    Check(back.XRayTunnels[0].Id == "abc" && back.XRayTunnels[0].Name == "DE", "tunnels survive json round trip");
}
```

- [ ] **Step 3: Запустить** `dotnet run --project Windows/tests/ProfileLogic.Tests` — Expected: ошибка компиляции (`XRayTunnelLogic`/`XRayTunnels` не существуют).

- [ ] **Step 4: Реализовать** `XRayTunnelConfig`, поля `AppSettings`, `[JsonSerializable(typeof(XRayTunnelConfig))]` и `List<XRayTunnelConfig>` в `AppSettingsContext`, `Migrate`, `MirrorLegacy`. Миграция срабатывает, только если список пуст и `XRay?.ServerAddress` не пуст; имя = `Sni`, иначе `ServerAddress`. `AppSettingsContext` должен быть видим тестам (`internal` → тесты компилируют тот же файл, ок).

- [ ] **Step 5: Запустить тесты** — Expected: `All tests passed.`

- [ ] **Step 6: Commit** `feat(xray): tunnel list model with legacy migration and rollback mirror`

---

### Task 2: Порты, имена, импорт имени из vless

**Files:**
- Modify: `Windows/gui/Services/XRayTunnelLogic.cs`
- Test: `Windows/tests/ProfileLogic.Tests/Program.cs`

**Interfaces:**
- Consumes: `XRayTunnelConfig` (Task 1).
- Produces (в `XRayTunnelLogic`):
  - `(string Socks, string Http) NextFreePorts(IEnumerable<XRayTunnelConfig> tunnels, IReadOnlySet<int> reservedPorts)`
  - `XRayPortError ValidatePorts(XRayTunnelConfig candidate, IEnumerable<XRayTunnelConfig> allTunnels, IReadOnlySet<int> reservedPorts)` — `enum XRayPortError { None, InvalidSocks, InvalidHttp, SameAsSocks, SocksTaken, HttpTaken }`. `allTunnels` может содержать сам `candidate` (по `Id`) — он игнорируется. `reservedPorts` = порты записей `127.0.0.1:<p>` из всех профилей, **кроме** текущего порта этого же туннеля (это собирает вызывающий код).
  - `string? TunnelDisplayName(string type, string host, string port, IEnumerable<XRayTunnelConfig> tunnels)` → `XRay · <Name> (:<port>)` для `SOCKS5` + `127.0.0.1` + порт = `LocalPort` туннеля, иначе `null`.
  - `string NameFromVless(string url, string sni, string address)` — фрагмент после `#` (URL-decoded, trimmed), иначе `sni`, иначе `address`.

- [ ] **Step 1: Написать падающие тесты:**

```csharp
var T = (string id, string s, string h) => new XRayTunnelConfig { Id = id, Name = id, LocalPort = s, HttpPort = h };
var none = new HashSet<int>();
Check(XRayTunnelLogic.NextFreePorts(new XRayTunnelConfig[0], none) == ("10808", "10809"), "NextFreePorts_Empty_Default");
Check(XRayTunnelLogic.NextFreePorts(new[] { T("a","10808","10809") }, none) == ("10810", "10811"), "NextFreePorts_SkipsUsedPair");
Check(XRayTunnelLogic.NextFreePorts(new[] { T("a","10808","10809") }, new HashSet<int>{10811}) == ("10812", "10813"), "NextFreePorts_SkipsReservedProfilePort");
Check(XRayTunnelLogic.NextFreePorts(new[] { T("a","10810","10809") }, none) == ("10812", "10813"), "NextFreePorts_PairNeedsBothFree");

var all = new[] { T("a","10808","10809"), T("b","10810","10811") };
Check(XRayTunnelLogic.ValidatePorts(T("b","10810","10811"), all, none) == XRayPortError.None, "ValidatePorts_OwnPortsOk");
Check(XRayTunnelLogic.ValidatePorts(T("b","10808","10811"), all, none) == XRayPortError.SocksTaken, "ValidatePorts_SocksOfOtherTunnel");
Check(XRayTunnelLogic.ValidatePorts(T("b","10810","10808"), all, none) == XRayPortError.HttpTaken, "ValidatePorts_HttpCollidesWithOtherSocks");
Check(XRayTunnelLogic.ValidatePorts(T("b","10810","10810"), all, none) == XRayPortError.SameAsSocks, "ValidatePorts_SameAsSocks");
Check(XRayTunnelLogic.ValidatePorts(T("b","70000","10811"), all, none) == XRayPortError.InvalidSocks, "ValidatePorts_InvalidSocks");
Check(XRayTunnelLogic.ValidatePorts(T("c","10900","10901"), all, new HashSet<int>{10900}) == XRayPortError.SocksTaken, "ValidatePorts_ReservedByProfileRecord");

Check(XRayTunnelLogic.TunnelDisplayName("SOCKS5","127.0.0.1","10810", all) == "XRay · b (:10810)", "DisplayName_Tunnel");
Check(XRayTunnelLogic.TunnelDisplayName("HTTP","127.0.0.1","10810", all) == null, "DisplayName_HttpNotTunnel");
Check(XRayTunnelLogic.TunnelDisplayName("SOCKS5","192.168.1.5","10810", all) == null, "DisplayName_OtherHost");

Check(XRayTunnelLogic.NameFromVless("vless://u@h:443?sni=s#%F0%9F%87%A9%F0%9F%87%AA%20Germany","s","h") == "🇩🇪 Germany", "NameFromVless_EncodedFragment");
Check(XRayTunnelLogic.NameFromVless("vless://u@h:443?sni=s","s","h") == "s", "NameFromVless_NoFragment_Sni");
Check(XRayTunnelLogic.NameFromVless("vless://u@h:443#","","h") == "h", "NameFromVless_EmptyFragment_Address");
```

- [ ] **Step 2: Запустить** — Expected: ошибка компиляции.
- [ ] **Step 3: Реализовать** четыре функции и `XRayPortError`. Порты занятые = `LocalPort`+`HttpPort` всех туннелей кроме `candidate.Id` ∪ `reservedPorts`. `NextFreePorts` перебирает `socks = 10808, 10810, …` до 65534, пара `(socks, socks+1)` должна быть свободна целиком.
- [ ] **Step 4: Запустить тесты** — Expected: `All tests passed.`
- [ ] **Step 5: Commit** `feat(xray): port allocation, validation and tunnel display names`

---

### Task 3: Операции над профилями (смена порта, удаление туннеля)

**Files:**
- Modify: `Windows/gui/Services/XRayTunnelLogic.cs`
- Test: `Windows/tests/ProfileLogic.Tests/Program.cs`

**Interfaces:**
- Consumes: `ProxyProfile`, `ProxyConfigEntry`, `ProxyRuleConfig` (`ProfileManager.cs`).
- Produces:
  - `const string LoopbackHost = "127.0.0.1"`.
  - `ProxyConfigEntry? FindTunnelRecord(ProxyProfile p, string port)` — `SOCKS5` + `127.0.0.1` + `port`.
  - `bool RetargetPort(ProxyProfile p, string oldPort, string newPort)` — меняет `Port` записи; true, если изменил.
  - `int CountRulesForPort(ProxyProfile p, string port)` — `Action=="PROXY"` и `ProxyConfigId` = id записи.
  - `enum TunnelDeleteAction { Block, Direct, Redirect }`
  - `bool ApplyTunnelDelete(ProxyProfile p, string port, TunnelDeleteAction action, string? redirectPort)` — правила на запись: `Block` → `Action="BLOCK", ProxyConfigId=0, FullConeUdp=false`; `Direct` → `"DIRECT"`, то же; `Redirect` → `ProxyConfigId` = id записи `redirectPort` (если её нет в профиле — добавить запись `SOCKS5 127.0.0.1:redirectPort` с `Id = max+1`). Затем запись `port` удаляется. True, если профиль изменился.

- [ ] **Step 1: Написать падающие тесты** (профиль: записи `1: SOCKS5 127.0.0.1:10808`, `2: SOCKS5 127.0.0.1:10810`; правила `a.exe→1 PROXY FullCone`, `b.exe→1 PROXY`, `c.exe→2 PROXY`, `d.exe DIRECT`):

```csharp
Check(XRayTunnelLogic.CountRulesForPort(p, "10808") == 2, "CountRules_OnlyProxyRulesOfRecord");
Check(XRayTunnelLogic.RetargetPort(p, "10808", "10820") && p.ProxyConfigs[0].Port == "10820" && p.ProxyRules[0].ProxyConfigId == 1, "RetargetPort_KeepsRuleLinks");
Check(!XRayTunnelLogic.RetargetPort(p, "11111", "10830"), "RetargetPort_NoRecord_NoChange");
// fresh p for each below
XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Block, null);
Check(p.ProxyRules.Take(2).All(r => r.Action == "BLOCK" && r.ProxyConfigId == 0 && !r.FullConeUdp), "Delete_Block");
Check(p.ProxyConfigs.All(c => c.Port != "10808") && p.ProxyRules[2].ProxyConfigId == 2, "Delete_RemovesRecord_OtherRulesIntact");
XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Direct, null);
Check(p.ProxyRules.Take(2).All(r => r.Action == "DIRECT"), "Delete_Direct");
XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Redirect, "10810");
Check(p.ProxyRules.Take(2).All(r => r.Action == "PROXY" && r.ProxyConfigId == 2) && p.ProxyRules[0].FullConeUdp, "Delete_Redirect_ExistingRecord_KeepsFullCone");
XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Redirect, "10812");
var added = XRayTunnelLogic.FindTunnelRecord(p, "10812");
Check(added != null && added.Id == 3 && p.ProxyRules[0].ProxyConfigId == 3, "Delete_Redirect_AddsMissingRecord");
Check(!XRayTunnelLogic.ApplyTunnelDelete(new ProxyProfile(), "10808", TunnelDeleteAction.Block, null), "Delete_NoRecord_NoChange");
```

- [ ] **Step 2: Запустить** — Expected: ошибка компиляции.
- [ ] **Step 3: Реализовать** функции.
- [ ] **Step 4: Запустить тесты** — Expected: `All tests passed.`
- [ ] **Step 5: Commit** `feat(xray): profile operations for tunnel port change and deletion`

---

### Task 4: XRayService на туннель + XRayTunnelManager

**Files:**
- Modify: `Windows/gui/Services/XRayService.cs`
- Create: `Windows/gui/Services/XRayTunnelManager.cs`

**Interfaces:**
- Consumes: `XRayTunnelConfig` (Task 1).
- Produces:
  - `XRayService.Start(XRayTunnelConfig cfg, string xrayPath)` вместо `Start(XRayConfig)`. Конфиг-файл: `%TEMP%\proxybridge_xray_{ProcessId}_{cfg.Id}.json`. Все сообщения `LogReceived` — с префиксом `XRay [{cfg.Name}]: ` вместо `XRay: ` / `XRay ERROR: ` → `XRay [{Name}] ERROR: `. `ResolveXRayPath(xrayPath)` — как сейчас.
  - `public sealed class XRayTunnelManager : IDisposable`:
    - `bool Start(XRayTunnelConfig cfg, string xrayPath)` — создаёт/переиспользует `XRayService` для `cfg.Id`.
    - `void Stop(string tunnelId)`, `void StopAll()`, `bool IsRunning(string tunnelId)`, `IReadOnlyCollection<string> RunningIds`.
    - `bool Restart(XRayTunnelConfig cfg, string xrayPath)` — Stop + Start, только этот туннель.
    - `void Remove(string tunnelId)` — Stop + Dispose сервиса.
    - `event Action<string>? LogReceived`, `event Action<string>? TunnelStarted`, `event Action<string,int>? TunnelStopped` (id, exitCode).
    - Сервисы на разные id никогда не разделяют состояние.

- [ ] **Step 1: Изменить `XRayService`** по интерфейсу выше; `Stop()` должен дождаться выхода процесса (`WaitForExit(2000)`) — иначе `Restart` упрётся в «порт занят».
- [ ] **Step 2: Создать `XRayTunnelManager`.**
- [ ] **Step 3: Сборка** `dotnet build Windows/gui/ProxyBridge.GUI.csproj -c Debug` — Expected: ошибки только в `MainWindowViewModel` (старый вызов `Start(XRayConfig)`), их чинит Task 5. Если хочется зелёной сборки в этом коммите — временно адаптировать вызов в `MainWindowViewModel` через `XRayTunnelConfig` с `Id="legacy"`.
- [ ] **Step 4: Commit** `feat(xray): per-tunnel XRayService and XRayTunnelManager`

---

### Task 5: MainWindowViewModel — туннели, прокси-записи, автостарт, статус

**Files:**
- Modify: `Windows/gui/ViewModels/MainWindowViewModel.cs` (поля 43-49, 196-197, 388-433, 846-1025, 1050, 1262, 1456-1461, `ProxyConfig` 1646-1704)
- Modify: `Windows/gui/Views/MainWindow.axaml:231-236,314-323`
- Modify: `Windows/gui/Resources/*.resx`, `Resources.Designer.cs`, `Services/Loc.cs` (строки статуса/меню)

**Interfaces:**
- Consumes: Tasks 1–4.
- Produces (для Tasks 6–7), публичные члены `MainWindowViewModel`:
  - `ObservableCollection<XRayTunnelItem> XRayTunnels` — `XRayTunnelItem : ViewModelBase { XRayTunnelConfig Config; string Id; string Name; string ServerDisplay ("addr:port"); string PortsDisplay (":s / :h"); XRayTunnelState State; bool IsRunning; }`, `enum XRayTunnelState { Stopped, Running, Crashed }`.
  - `string XRayPath { get; set; }` — сохраняет в `AppSettings.XRayPath`.
  - `Task<bool> StartTunnelAsync(string id)` — с диалогом загрузки бинаря, как сейчас `StartXRayCommand`.
  - `void StopTunnel(string id)`.
  - `void SaveTunnel(XRayTunnelConfig cfg)` — add или update по `Id`; при смене `LocalPort`: `EditProxyConfig` в ядре + `RetargetPort` во всех остальных профилях на диске; при изменении чего-либо кроме `Name` у запущенного — `Restart`; в конце `EnsureTunnelProxyConfig(cfg)` и обновление имён правил.
  - `IReadOnlySet<int> ReservedProfilePorts(string? exceptTunnelId)` — порты записей `127.0.0.1` из активного (`ProxyConfigs`) и всех остальных профилей, кроме текущего `LocalPort` туннеля `exceptTunnelId`; на вход `XRayTunnelLogic.ValidatePorts/NextFreePorts`.
  - `IReadOnlyList<(string Profile, int Rules)> RulesReferencingTunnel(string id)`.
  - `void DeleteTunnel(string id, TunnelDeleteAction action, string? redirectTunnelId)` — активный профиль: правила через `_proxyService.EditRule`/`SetRuleFullCone(false)` + `ProxyRules` VM, запись через `DeleteProxyConfig`; остальные профили — `ApplyTunnelDelete` + `SaveProfile`; затем `Remove` в менеджере, удаление из списка, сохранение настроек.
  - `ICommand ShowXRayTunnelsCommand`, `StartAutoStartTunnelsCommand`, `StopAllTunnelsCommand`.
  - `bool IsAnyXRayRunning`, `string XRayStatusText`, `string XRayStatusTooltip`.
  - `public static Func<ProxyConfig, string?>? ProxyConfig.NameResolver` — `DisplayName => NameResolver?.Invoke(this) ?? $"{Type} {Host}:{Port}"`; VM ставит резолвер на `XRayTunnelLogic.TunnelDisplayName(...)` по текущему списку и после изменений списка обновляет `ProxyConfigDisplay` у правил.

- [ ] **Step 1: Загрузка/сохранение.** В `LoadConfiguration` — `XRayTunnelLogic.Migrate(settings)` (если true — сразу сохранить); один метод `SaveXRaySettings()` пишет `XRayTunnels`, `XRayPath` и вызывает `MirrorLegacy`.
- [ ] **Step 2: Прокси-записи.** `Dictionary<string, uint> _tunnelConfigIds`; `EnsureTunnelProxyConfig(XRayTunnelConfig)` = текущий `EnsureXRayProxyConfig`, параметризованный туннелем. Вызывается **для всех туннелей** после старта ядра (место, где сейчас автостарт, стр. ~196), после `SwitchToProfile` (вместо стр. 1458-1461, словарь очищается) и в `SaveTunnel`.
- [ ] **Step 3: Старт/стоп/падение.** Подписки на события менеджера: `TunnelStarted` → `State=Running`; `TunnelStopped` пока `State==Running` и не наш `StopTunnel` → `Crashed`; лог через `QueueActivityLog`. Автостарт: после задержки 800 мс для каждого туннеля с `AutoStartXRay` и заполненными `ServerAddress/Uuid/PublicKey` — независимый `Start`, ошибка одного не прерывает цикл. Бинарь не найден → один лог «XRay auto-start skipped: binary not found».
- [ ] **Step 4: Статус.** `XRayStatusText`: 0 запущено → `XRay: Stopped` (локализовано); 1 → `XRay: <Name> · SOCKS5 :<s> · HTTP :<h>`; ≥2 → `XRay: <running> из <total> · <Name1>, <Name2>` (ru) / `XRay: <running> of <total> · …` (en). Tooltip — строка на туннель `<Name> · :s / :h` или `<Name> · остановлен` / `<Name> · упал (код N)`. В `MainWindow.axaml` точка индикатора биндится на `IsAnyXRayRunning`, у строки — `ToolTip.Tip="{Binding XRayStatusTooltip}"`.
- [ ] **Step 5: Меню.** Пункты: `Loc.MenuXRayTunnels` («Подключения XRay…» / «XRay connections…») → `ShowXRayTunnelsCommand` (окно появится в Task 6; до этого команда может открывать заглушку-лог), `Loc.MenuStartAutoStartTunnels` («Запустить все с автостартом» / «Start all with auto-start»), `Loc.MenuStopAllTunnels` («Остановить все» / «Stop all»). Старые `ShowXRaySettingsCommand`/`StartXRayCommand`/`StopXRayCommand` и их строки удалить. `Dispose` → `_tunnelManager.Dispose()`.
- [ ] **Step 6: Сборка** — Expected: без ошибок. Тесты Tasks 1–3 — `All tests passed.`
- [ ] **Step 7 (manual):** запустить GUI со старым `settings.json` (копия из 4.1.1, один XRay на 10808 и правило на него) → в логах один туннель, правило показывает `XRay · <SNI> (:10808)`, автостарт работает. Затем Review Focus 4 и 5 — руками добавить второй туннель в `settings.json`, проверить смену профиля и занятый порт (`python -m http.server 10810` занимает порт).
- [ ] **Step 8: Commit** `feat(xray): run multiple tunnels from the main window`

---

### Task 6: Окно «Подключения XRay» и окно редактирования

**Files:**
- Create: `Windows/gui/ViewModels/XRayTunnelsViewModel.cs`, `Windows/gui/Views/XRayTunnelsWindow.axaml`, `.axaml.cs`
- Modify: `Windows/gui/ViewModels/XRaySettingsViewModel.cs`, `Windows/gui/Views/XRaySettingsWindow.axaml(.cs)`
- Modify: `Windows/gui/ViewModels/MainWindowViewModel.cs` (`ShowXRayTunnelsCommand`)
- Modify: resx ×3, `Resources.Designer.cs`, `Loc.cs`

**Interfaces:**
- Consumes: Task 5 public members; `XRayTunnelLogic.ValidatePorts/NextFreePorts/NameFromVless`.
- Produces:
  - `XRaySettingsViewModel(XRayTunnelConfig initial, Func<XRayTunnelConfig, XRayPortError> validatePorts, Action<XRayTunnelConfig> onSave, Action onCancel)`; новое свойство `Name` (обязательное, ошибка `NameError`); `XRayPath` удалён из VM и окна (секция «Binary» убрана, `OnBrowseXRayPath` переезжает в `XRayTunnelsWindow`). Импорт vless в окне редактирования заполняет `Name`, только если оно пустое (через `NameFromVless`). `onSave` получает конфиг с тем же `Id`.
  - `XRayTunnelsViewModel(MainWindowViewModel main)` — `Tunnels` (= `main.XRayTunnels`), `SelectedTunnel`, команды `Add`, `ImportVless` (поле ввода ссылки + кнопка, создаёт туннель сразу с портами из `NextFreePorts` и именем из `NameFromVless`), `Edit`, `Duplicate` (копия, новый `Id`, имя `<Name> (копия)`/`(copy)`, новые порты), `Delete` (Task 7), `ToggleRun(item)`, `XRayPath` + Browse.

- [ ] **Step 1: `XRaySettingsViewModel`** — новый конструктор, `Name`, маппинг `XRayPortError` → `LocalPortError`/`HttpPortError` (тексты: «Порт уже используется подключением или правилом» / «Port is already used by another connection or proxy rule»; остальные — существующие).
- [ ] **Step 2: Окно-список** по макету (вариант A): строка = индикатор (зелёный `#FF4CAF50` Running / серый `#FF6E6E6E` Stopped / красный `#FFFF6B6B` Crashed), имя, `ServerDisplay`, `PortsDisplay`, кнопка «Старт»/«Стоп»; под списком кнопки «+ Добавить», «Импорт vless://», «Изменить», «Дублировать», «Удалить»; секция «Исполняемый файл xray» с путём и «Обзор…»; «Закрыть». Стили — копия `Window.Styles` из `XRaySettingsWindow.axaml`. Двойной клик по строке = «Изменить».
- [ ] **Step 3: Строки** en/ru/zh(en) для всего нового текста окна + `Designer.cs` + `Loc`.
- [ ] **Step 4: Сборка** — без ошибок. **Manual:** добавить 2 туннеля (второй получает 10810/10811), импортировать vless с `#Germany`, попытаться поставить второму порт 10808 → ошибка; запустить оба, остановить один — второй работает (в логах xray активность только у него).
- [ ] **Step 5: Commit** `feat(xray): XRay connections window`

---

### Task 7: Диалог удаления туннеля

**Files:**
- Create: `Windows/gui/ViewModels/XRayTunnelDeleteViewModel.cs`, `Windows/gui/Views/XRayTunnelDeleteWindow.axaml(.cs)`
- Modify: `Windows/gui/ViewModels/XRayTunnelsViewModel.cs` (команда `Delete`), resx ×3, `Designer.cs`, `Loc.cs`

**Interfaces:**
- Consumes: `MainWindowViewModel.RulesReferencingTunnel`, `DeleteTunnel`, `TunnelDeleteAction`.
- Produces: `XRayTunnelDeleteViewModel(string tunnelName, IReadOnlyList<(string Profile,int Rules)> refs, IReadOnlyList<XRayTunnelItem> redirectTargets, Action<TunnelDeleteAction, string?> onConfirm, Action onCancel)`.

- [ ] **Step 1:** Если `RulesReferencingTunnel` пуст — обычное подтверждение «Удалить подключение «<Name>»?» → `DeleteTunnel(id, TunnelDeleteAction.Block, null)` (правил нет, действие ни на что не влияет).
- [ ] **Step 2:** Иначе — окно: заголовок «На «<Name>» ссылаются N правил», список «профиль — K правил», три радиокнопки «Заблокировать» / «Пускать напрямую (без VPN)» / «Перенаправить в:» + ComboBox других туннелей (по умолчанию выбрано «Заблокировать»; «Перенаправить» недоступно, если других туннелей нет), кнопки «Удалить» и «Отмена».
- [ ] **Step 3: Строки** en/ru/zh(en).
- [ ] **Step 4: Manual:** два профиля, в каждом правило на «США»; удалить «США» с «Перенаправить в Германию» → в обоих профилях правила показывают `XRay · Германия (:10808)`, трафик идёт через Германию; повторить с «Заблокировать» → правила `BLOCK`.
- [ ] **Step 5: Commit** `feat(xray): ask what to do with rules when deleting a tunnel`

---

### Task 8: README и финальная проверка

**Files:**
- Modify: `README.md` (разделы «XRay Reality» en и ru)

- [ ] **Step 1:** Добавить пункт: en — «**Multiple tunnels** — run several VLESS+REALITY connections at once (e.g. one per country), each with its own local ports, and route each app to its own country from the proxy rules»; ru — «**Несколько туннелей** — несколько VLESS+REALITY подключений одновременно (например, по одному на страну), у каждого свои локальные порты; каждое приложение направляется в свою страну через правила прокси».
- [ ] **Step 2:** `dotnet run --project Windows/tests/ProfileLogic.Tests` → `All tests passed.`; `dotnet build Windows/gui/ProxyBridge.GUI.csproj -c Release` → без ошибок.
- [ ] **Step 3 (manual e2e):** два туннеля на локальный тестовый xray-сервер (`Windows/tests/xray-local-socks.json`, запущенный дважды на разных портах), `curl.exe` и `python.exe` на разные туннели правилами; остановка одного не рвёт второй; Review Focus 1 со старым `settings.json`.
- [ ] **Step 4: Commit** `docs: mention multiple XRay tunnels in README`
