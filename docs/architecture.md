# Seedarr Architecture

## System Overview

Seedarr is a BitTorrent seeding simulator built on the *arr-family (Sonarr/Radarr) application framework. It simulates seeding activity for torrent files without transferring real data.

```mermaid
graph TB
    subgraph "Seedarr Application"
        subgraph "Frontend"
            UI[React SPA<br/>TypeScript + Webpack 5]
        end

        subgraph "API Layer"
            API[REST API V1<br/>ASP.NET Controllers]
            SR[SignalR Hub<br/>/signalr/messages]
        end

        subgraph "Core Domain"
            TE[Torrent Engine]
            SE[Seeding Simulator]
            TC[Tracker Communication]
            PP[Peer Protocol]
            SIM[Client Simulation]
        end

        subgraph "Infrastructure"
            DB[(SQLite/PostgreSQL<br/>Dapper + FluentMigrator)]
            CFG[Configuration<br/>XML + DB]
            CMD[Command System<br/>3 Workers]
            EVT[Event Aggregator]
            SCH[Task Scheduler]
        end
    end

    subgraph "External"
        TR[BitTorrent Trackers<br/>HTTP + UDP]
        PE[Peers<br/>TCP + uTP]
        DHT_NET[DHT Network]
        ARR[Sonarr / Radarr / Lidarr<br/>API v3]
    end

    UI <-->|HTTP + WebSocket| API
    UI <-->|Real-time| SR
    API --> TE
    API --> SE
    TE --> DB
    SE --> TC
    SE --> PP
    SE --> SIM
    TC --> TR
    PP --> PE
    TE --> DHT_NET
    TE --> ARR
    CMD --> EVT
    SCH --> CMD
```

## Project Dependency Graph

```mermaid
graph LR
    Console[Seedarr.Console] --> Host[Seedarr.Host]
    Host --> ApiV1[Seedarr.Api.V1]
    Host --> SignalR[Seedarr.SignalR]
    ApiV1 --> Http[Seedarr.Http]
    Http --> Core[Seedarr.Core]
    SignalR --> Common[Seedarr.Common]
    Core --> Common
    Http --> Common
```

| Project          | Directory           | Responsibility                                                                 |
| ---------------- | ------------------- | ------------------------------------------------------------------------------ |
| Seedarr.Common   | `NzbDrone.Common/`  | DI container, logging, HTTP utilities, disk operations, serialization, caching |
| Seedarr.Core     | `NzbDrone.Core/`    | All domain logic: torrents, seeding, trackers, peers, protocols, simulation    |
| Seedarr.SignalR  | `NzbDrone.SignalR/` | Single SignalR hub for real-time browser updates                               |
| Seedarr.Http     | `Seedarr.Http/`     | REST framework, middleware, auth, versioned routing                            |
| Seedarr.Api.V1   | `Seedarr.Api.V1/`   | API controllers (19 files, 24 controller classes, ~75 endpoints)               |
| Seedarr.Host     | `NzbDrone.Host/`    | Kestrel web server, startup pipeline, middleware registration                  |
| Seedarr.Console  | `NzbDrone.Console/` | Console entry point, restart loop                                              |
| Seedarr.Frontend | `Seedarr.Frontend/` | React SPA                                                                      |

## NzbDrone Fork Pattern

```mermaid
graph TD
    subgraph "Directory Names (NzbDrone.*)"
        NC[NzbDrone.Common/]
        NCR[NzbDrone.Core/]
        NH[NzbDrone.Host/]
        NCO[NzbDrone.Console/]
        NS[NzbDrone.SignalR/]
    end

    subgraph "New Directories (Seedarr.*)"
        SH[Seedarr.Http/]
        SA[Seedarr.Api.V1/]
        SF[Seedarr.Frontend/]
    end

    subgraph "Directory.Build.props"
        MAP[RootNamespace mapping<br/>NzbDrone.* dirs keep NzbDrone namespace<br/>Seedarr.* dirs use Seedarr namespace]
    end

    NC --> MAP
    NCR --> MAP
    NH --> MAP
    NCO --> MAP
    NS --> MAP
    SH --> MAP
    SA --> MAP
```

## Request Flow

```mermaid
sequenceDiagram
    participant Browser
    participant Kestrel
    participant Auth
    participant Controller
    participant Service
    participant Repository
    participant DB
    participant SignalR

    Browser->>Kestrel: HTTP Request
    Kestrel->>Auth: Authentication Middleware
    Auth->>Controller: Authorized Request
    Controller->>Service: Business Logic
    Service->>Repository: Data Access
    Repository->>DB: Dapper Query
    DB-->>Repository: Results
    Repository-->>Service: Model
    Service-->>Controller: Model
    Controller-->>Browser: Resource (JSON)
    Controller->>SignalR: Broadcast Update
    SignalR-->>Browser: WebSocket Push
```

## Command/Event System

```mermaid
graph TD
    subgraph "Command Pipeline"
        TRIGGER[Trigger<br/>API / Scheduler / Internal] --> CMD[Command]
        CMD --> QUEUE[Command Queue]
        QUEUE --> W1[Worker 1]
        QUEUE --> W2[Worker 2]
        QUEUE --> W3[Worker 3]
        W1 --> EXEC["IExecute&lt;T&gt; Handler"]
        W2 --> EXEC
        W3 --> EXEC
    end

    subgraph "Event Pipeline"
        EXEC --> EVT[EventAggregator.PublishEvent]
        EVT --> H1["IHandle&lt;T&gt; Handler 1"]
        EVT --> H2["IHandle&lt;T&gt; Handler 2"]
        EVT --> H3["IHandle&lt;T&gt; Handler N"]
    end
```

## DI Container (DryIoc)

Auto-registration rules:

- **Interfaces** registered as **Singleton** (one instance per application lifetime)
- **Concrete classes** registered as **Transient** (new instance per resolution)
- No manual wiring needed for standard services
- Convention: `IFooService` + `FooService` auto-matched by DryIoc scanner

## Database Layer

14 tables across 17 migrations. All models extend `ModelBase` (int Id) or `ProviderDefinition` (adds Name, Implementation, ConfigContract, Settings, Enable, Priority).

```mermaid
graph TD
    subgraph "ORM Stack"
        REPO["BasicRepository&lt;T&gt;"] --> DAPPER[Dapper]
        DAPPER --> CONN[IDbConnection]
        CONN --> SQLITE[SQLite]
        CONN --> PG[PostgreSQL]
    end

    subgraph "Migration (17 total)"
        FM[FluentMigrator] --> MIG1["001_initial_setup"]
        FM --> MIG2["002_add_torrents"]
        FM --> MIG3["003-017..."]
    end

    subgraph "Core Models (ModelBase)"
        MB[ModelBase<br/>int Id] --> TORRENT[Torrent]
        MB --> TF[TorrentFile]
        MB --> TE[TrackerEntry]
        MB --> SS[SpeedSchedule]
        MB --> TAG[Tag]
    end

    subgraph "Provider Models (ProviderDefinition)"
        PD[ProviderDefinition] --> TPD[TrackerProviderDefinition]
        PD --> CPD[ClientProfileDefinition]
        PD --> ACD[ArrConnectionDefinition]
        PD --> DCD[DownloadClientDefinition]
        PD --> ID[IndexerDefinition]
        PD --> ND[NotificationDefinition]
    end
```

## Hit and Run plugins

Private-tracker HnR handling is a plugin layer on top of the existing ratio and seed-time stack. An active concrete plugin is the decider while a torrent is on that tracker list. When the plugin is off, or the row is gone, inbuilt `RatioLimit` / `SeedingTimeLimit` / tags / category / global rules run unchanged.

```mermaid
flowchart TD
  action["Stop / pause / auto-remove"] --> force{Force Start?}
  force -->|yes| keep[Keep seeding]
  force -->|no| plugin{HnR plugin active for this tracker?}
  plugin -->|no| builtin[Inbuilt ratio / time / tags / category]
  plugin -->|yes| onList{Torrent on that plugin HnR list?}
  onList -->|yes| keep
  onList -->|no| builtin
```

| Layer | Responsibility |
| --- | --- |
| `HnrCoordinator` | Poll, match, add via `AddTorrentCommand`, lock, release, and apply opt-in cleanup candidates |
| `HnrPluginBase` | Cookie/session, HTTP, pagination, `.torrent` download, cleanup-page access, debug |
| Concrete `IHnrPlugin` | One class per tracker website: `ParseRows`, hosts, clearance rule, optional cleanup list |
| `BtnHnrPlugin` | BroadcastTheNet Hit and Runs page (`119 / 120 hours`, cookie session) |
| `IpTorrentsHnrPlugin` | IPTorrents `seeding_required.php` plus `/peers` active-torrent status (cookie session, 14 days or 1.0 ratio, announce hosts `routing.bgp.technology` / `ssl.empirehost.me` / `localhost.stackoverflow.tec` / `localhost.stackoverflow.tech`); deletion of rows marked `Requirement met` is opt-in and disabled by default |
| `TorrentLeechHnrPlugin` | TorrentLeech profile or configured HnR page, table parsing with cookie session, configurable seed-time and ratio fallback |
| `FileListHnrPlugin` | FileList account or configured HnR page, table parsing with cookie session, configurable seed-time and ratio fallback |
| `PrivateHdHnrPlugin` | PrivateHD `/profile/{username}/history?hnr=1` H&R history page, `tracker.privatehd.to` announce host, profile username substitution, `[data-hnr]` row filtering, H&R tooltip required duration, upload/download/ratio/updated parsing, and exact torrent/download URL extraction; pagination remains pending |
| `HnrPolicyGate` | Blocks stop/pause/delete for obligated torrents |
| Settings > Hit and Run | Per-plugin settings, parsed list, active cleanup candidates, debug, and the HnR queue |

## Code Analysis

- **StyleCop.Analyzers** enforced on all projects (`TreatWarningsAsErrors=true`)
- `EnforceCodeStyleInBuild=true`
- **Polly 8** resilience pipelines for external API calls (retry + circuit breaker)
- **FluentValidation** for API request validation
