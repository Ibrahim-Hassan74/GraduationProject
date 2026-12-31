# Wasla — Smart Microbus Management Platform

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://opensource.org/licenses/MIT)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Docker](https://img.shields.io/badge/Docker-Supported-2496ED?logo=docker)](https://www.docker.com/)
[![Architecture](https://img.shields.io/badge/Architecture-Clean-brightgreen)]()
[![PRs Welcome](https://img.shields.io/badge/PRs-welcome-brightgreen.svg)](http://makeapullrequest.com)

> A production-grade, real-time transportation management system built with ASP.NET Core 10 and Clean Architecture.

Wasla digitizes Egypt's informal microbus transit system — replacing paper-based station management with real-time GPS tracking, encrypted QR operations, automated trip lifecycle management, and WhatsApp-powered OTP authentication.

---

## Live Links

Explore the live production environment of the Wasla platform:

- **[Swagger API Documentation](https://smart-microbus.runasp.net/swagger/index.html)** - Explore and test the ASP.NET Core REST APIs.
- **[Admin Dashboard](https://smartmicrobus.web.app/overview)** - The web-based station management portal built with Angular.
- **[Mobile App Download](https://smart-microbus.runasp.net/app/)** - Download the Flutter-based passenger and driver application.

---

## Table of Contents

- [Live Links](#live-links)
- [The Problem We Solve](#the-problem-we-solve)
- [The Solution & Features](#the-solution--features)
- [Project Ecosystem](#project-ecosystem)
- [Architecture Overview](#architecture-overview)
- [Tech Stack](#tech-stack)
- [Clean Architecture](#clean-architecture)
- [Domain Model](#domain-model)
- [Authentication & Authorization](#authentication--authorization)
- [API Reference](#api-reference)
- [SignalR Real-Time Hubs](#signalr-real-time-hubs)
- [Background Jobs](#background-jobs)
- [Key Engineering Decisions](#key-engineering-decisions)
- [WhatsApp Integration](#whatsapp-integration)
- [Docker Deployment](#docker-deployment)
- [Getting Started](#getting-started)
- [Environment Variables](#environment-variables)
- [Project Structure](#project-structure)

---

## The Problem We Solve

Every day in Egypt, over **14 million people** rely on informal microbuses for transportation. Despite being the backbone of public transit, the system operates almost entirely manually using paper notebooks and verbal communication.

This creates massive inefficiencies across the board:

- **For Passengers:** No visibility into bus availability. Passengers don't know if they will wait 5 minutes or an hour, cannot track incoming buses, and frequently fall victim to overcharging because official fares aren't digitized.
- **For Drivers:** Wasted hours sitting in unmanaged queues without knowing their exact turn. Disputes frequently break out over line-cutting and manual queue mismanagement.
- **For Station Staff:** Managing hundreds of vehicles daily with paper notebooks leads to slow dispatch times, human error, and chaos at the station gates.
- **For Management:** Zero live visibility. Managers cannot see how many trips are completed, whether the station is running at capacity, or track passenger complaints.

**Wasla** was built to solve this by introducing real-time tracking, digital queues, encrypted QR authentication, and automated workflows to an industry that has operated offline for decades.

---

## The Solution & Features

Wasla digitizes the entire microbus transportation workflow, offering dedicated applications and dashboards tailored to each role:

- **Passengers:** View available microbuses at any station, track incoming buses in real time on a live map, and see exact ETAs and official fares. Passengers can find the nearest station, save favorite routes, and file reports against driver misconduct.
- **Drivers:** Gain full visibility into their exact queue position. Drivers know exactly who is ahead of them and their estimated wait time. They check in and check out using encrypted QR codes—eliminating paper and verbal arguments.
- **Station Staff:** Manage the queue digitally. When a driver scans their QR code at the gate, the system automatically validates the token, updates the queue, and creates a trip. No manual data entry needed.
- **Station Managers:** Access a comprehensive web dashboard with live analytics, real-time monitoring, trip reports, driver management, and a complete reporting system to resolve passenger complaints.
- **System Admins:** Have full control over the platform's infrastructure. Admins can create and manage stations (update names, map locations, or perform soft deletes), register station managers, reassign managers between stations, monitor background scheduled tasks via the Hangfire dashboard, and manage the WhatsApp messaging infrastructure (authenticating and monitoring the Node.js sender engine via the dedicated WhatsApp dashboard).

---

## Project Ecosystem

This repository is the central backend API for the Wasla platform. The complete system is a distributed ecosystem consisting of multiple specialized applications and microservices.

### Related Repositories

| Repository              | Description                              | Link                                                                       |
| ----------------------- | ---------------------------------------- | -------------------------------------------------------------------------- |
| **Backend** (This Repo) | Main ASP.NET Core backend                | [GraduationProject](https://github.com/Ibrahim-Hassan74/GraduationProject) |
| **Dashboard**           | Angular management dashboard             | [smart-bus-web](https://github.com/Mustafa-Mo7amed/smart-bus-web)          |
| **Mobile**              | Flutter passenger and driver application | [smart-microbus](https://github.com/a7medhosny/smart-microbus)             |
| **WhatsApp Sender**     | ASP.NET Core messaging gateway           | [whatsapp-sender](https://github.com/Ibrahim-Hassan74/whatsapp-sender)     |
| **WhatsApp Service**    | Node.js headless WhatsApp engine         | [whatsapp-service](https://github.com/Ibrahim-Hassan74/whatsapp-service)   |
| **WhatsApp Dashboard**  | Angular WhatsApp dashboard               | [whatsapp-dashboard](https://github.com/Ibrahim-Hassan74/whatsapp-client)  |

---

## Architecture Overview

```mermaid
graph TB
    subgraph Clients
        FL["Flutter Mobile App (Passengers · Drivers · Staff)"]
        ANG["Angular Dashboard (Admins · Managers)"]
        WAC["WhatsApp Client (QR Scanner Dashboard)"]
    end

    subgraph "ASP.NET Core 10 Backend"
        API["API Layer (Controllers · Middleware · Hubs · Filters)"]
        CORE["Core Layer (Services · Entities · DTOs · Contracts)"]
        INFRA["Infrastructure Layer (Repositories · DbContext · UoW)"]
    end

    subgraph Infrastructure
        SQL[("SQL Server 2022 (+ NetTopologySuite)")]
        HF["Hangfire (Background Jobs)"]
    end

    subgraph "External Services"
        OSRM["OSRM (Routing Engine)"]
        WAS["WhatsApp Sender API (Gateway)"]
        WASVC["WhatsApp Service (Node.js + Puppeteer)"]
    end

    FL -->|REST + SignalR| API
    ANG -->|REST + SignalR| API
    WAC -->|SignalR| WAS

    API --> CORE
    CORE --> INFRA
    INFRA --> SQL

    CORE -->|HTTP| OSRM
    CORE -->|HTTP + x-node-token| WAS
    WAS -->|HTTP| WASVC
    HF --> CORE

    style API fill:#4FC3F7,color:#000
    style CORE fill:#81C784,color:#000
    style INFRA fill:#FFB74D,color:#000
```

### System Component Diagram

```mermaid
graph LR
    subgraph "4 SignalR Hubs"
        H1["DriverQueueHub (Queue position updates)"]
        H2["DriverDashboardHub (Status changes)"]
        H3["LocationTrackingHub (GPS coordinates)"]
        H4["RouteTrackingHub (Live route counts + ETA)"]
    end

    subgraph "4 Realtime Services"
        S1["SignalRQueueNotificationService"]
        S2["SignalRDashboardNotificationService"]
        S3["LocationBroadcastService"]
        S4["SignalRRouteTrackingNotificationService"]
    end

    S1 --> H1
    S2 --> H2
    S3 --> H3
    S4 --> H4
```

---

## Tech Stack

| Category             | Technologies                                                         |
| :------------------- | :------------------------------------------------------------------- |
| **Runtime**          | ASP.NET Core 10, C# 14, .NET 10                                      |
| **Database**         | SQL Server 2022, Entity Framework Core 10, NetTopologySuite (Spatial) |
| **Cache**            | IMemoryCache (in-process)                                            |
| **Real-Time**        | SignalR WebSockets (4 hubs)                                          |
| **Auth**             | ASP.NET Identity, JWT (HMAC-SHA256), Refresh Token Rotation          |
| **Background Jobs**  | Hangfire with SQL Server Storage + Hangfire.Console                  |
| **Routing Engine**   | OSRM (Open Source Routing Machine)                                   |
| **Security**         | AES-GCM Encryption, bcrypt OTP Hashing, Rate Limiting                |
| **Containerization** | Docker, Docker Compose, Multi-Stage Builds                           |
| **API Design**       | RESTful, API Versioning (v1/v2), Swagger/OpenAPI                     |
| **Reporting**        | ClosedXML (Excel Generation)                                         |
| **Image Processing** | SkiaSharp with Linux native assets                                  |
| **Mapping**          | AutoMapper                                                           |
| **Localization**     | IStringLocalizer + .resx (Arabic/English)                            |
| **Logging**          | Serilog                                                              |

---

## Clean Architecture

```mermaid
graph TB
    subgraph "SmartMicrobus.API"
        direction TB
        CTRL["Controllers (11 controllers)"]
        HUBS["SignalR Hubs (4 hubs)"]
        MW["Middleware (Exception · Hangfire JWT)"]
        RT["Realtime Services (4 notification services)"]
        FILT["Filters (Hangfire authorization · OpenAPI)"]
        PROG["Program.cs (DI · Pipeline · Config)"]
    end

    subgraph "SmartMicrobus.Core"
        direction TB
        SVC["Services (10 service directories)"]
        SC["ServiceContracts (11 interface directories)"]
        ENT["Domain Entities (16 entities)"]
        DTO_["DTOs (86 data transfer objects)"]
        ENUM["Enums (15 enumerations)"]
        IDENT["Identity Entities (ApplicationUser · ApplicationRole)"]
        OPTS["Options (Configuration POCOs)"]
        HELP["Helpers (ApiResponse · Pagination · GeoValidator)"]
    end

    subgraph "SmartMicrobus.Infrastructure"
        direction TB
        REPO["Repositories (17 implementations)"]
        UOW["Unit of Work"]
        DBCTX["ApplicationDbContext (EF Core configuration)"]
        MIG["Migrations"]
    end

    CTRL --> SC
    HUBS --> SC
    RT --> HUBS
    SVC -.implements.-> SC
    SVC --> UOW
    REPO -.implements.-> SC
    UOW --> DBCTX
    DBCTX --> ENT

    style CTRL fill:#4FC3F7,color:#000
    style SVC fill:#81C784,color:#000
    style REPO fill:#FFB74D,color:#000
```

### Layer Rules

| Layer              | Depends On | Never Depends On          |
| :----------------- | :--------- | :------------------------ |
| **API**            | Core       | Infrastructure (directly) |
| **Core**           | Nothing    | API, Infrastructure       |
| **Infrastructure** | Core       | API                       |

---

## Domain Model

```mermaid
erDiagram
    ApplicationUser ||--o| Driver : "is a"
    ApplicationUser ||--o| Passenger : "is a"
    ApplicationUser ||--o| Manager : "is a"
    ApplicationUser ||--o| Staff : "is a"
    ApplicationUser ||--o| Photo : "has"

    Station ||--o{ Route : "has routes"
    Station ||--o{ Queue : "has queues"
    Station ||--o{ Manager : "managed by"
    Station ||--o{ Staff : "staffed by"
    Station |o--o{ Driver : "owns"
    Station |o--o{ Microbus : "owns"
    Station |o--o{ DriverReport : "responsible at submission"

    Route ||--o{ Queue : "has queue"
    Route ||--o{ Microbus : "serves"
    Route ||--o{ Trip : "traveled on"
    Route ||--o{ FavoriteRoute : "favorited"

    Driver ||--o| Microbus : "drives"
    Driver ||--o{ QueueItem : "queues in"
    Driver ||--o{ Trip : "makes trips"
    Driver ||--o{ DriverReport : "reported"

    Queue ||--o{ QueueItem : "contains"

    Passenger ||--o{ DriverReport : "files"
    Passenger ||--o{ FavoriteRoute : "saves"

    DriverReport ||--o{ DriverReportReason : "has reasons"
    ReportReason ||--o{ DriverReportReason : "referenced by"

    ApplicationUser {
        Guid Id PK
        string DisplayName
        string PhoneNumber
        string RefreshTokenHash
        bool IsDeleted
    }

    Station {
        Guid Id PK
        string Name
        Point Location
        string Address
    }

    Route {
        Guid Id PK
        string Name
        decimal Fare
        double Distance
        double Duration
        Guid FromStationId FK
        Guid ToStationId FK
    }

    Driver {
        Guid Id PK
        string LicenseNumber
        Guid UserId FK
        Guid StationId FK
    }

    Microbus {
        Guid Id PK
        Guid StationId FK
        string PlateNumber
        string QrCode
        string Model
        string Color
        int PassengerCount
        Guid RouteId FK
        Guid DriverId FK
    }

    Trip {
        Guid Id PK
        Guid StationId FK
        TripStatus Status
        DateTimeOffset StartTime
        DateTimeOffset EndTime
        Guid DriverId FK
        Guid RouteId FK
    }

    QueueItem {
        Guid Id PK
        int Position
        QueueStatus Status
        DateTimeOffset JoinedAt
        Guid QueueId FK
        Guid DriverId FK
    }

    DriverReport {
        Guid Id PK
        Guid StationId FK
        string Description
        ReportStatus Status
        DateTimeOffset CreatedAt
        Guid PassengerId FK
        Guid DriverId FK
    }
```

### Enumerations

| Enum                    | Values                                          | Used In                   |
| :---------------------- | :---------------------------------------------- | :------------------------ |
| `UserRole`              | Admin, Manager, Staff, Driver, Passenger, Owner | JWT claims, `[Authorize]` |
| `DriverDashboardStatus` | Available, InQueue, OnTrip                      | Driver mobile app         |
| `QueueStatus`           | Waiting, YourTurn, Skipped, InTrip              | Queue management          |
| `TripStatus`            | Started, Completed, Cancelled, Expired          | Trip lifecycle            |
| `ReportStatus`          | Pending, Reviewed                               | Complaint resolution      |
| `TransportMode`         | Driving, Walking                                | OSRM route queries        |

---

## Authentication & Authorization

```mermaid
sequenceDiagram
    participant User
    participant API
    participant AuthService
    participant Identity
    participant WhatsApp
    participant JWT

    User->>API: POST /register-driver
    API->>AuthService: RegisterDriverAsync()
    AuthService->>Identity: CreateAsync(user)
    AuthService->>AuthService: Generate 6-digit OTP
    AuthService->>Identity: Hash OTP via PasswordHasher
    AuthService->>Identity: Store as UserToken
    AuthService->>WhatsApp: Send OTP via HTTP
    API-->>User: 200 OK (awaiting confirmation)

    User->>API: POST /confirm-account {phone, otp}
    API->>AuthService: ConfirmAccountAsync()
    AuthService->>Identity: Verify hashed OTP
    API-->>User: Account confirmed
    User->>API: POST /login
    AuthService->>JWT: Issue access and refresh tokens
    API-->>User: 200 OK {token, refreshToken}

    User->>API: POST /generate-new-jwt-token {token, refreshToken}
    API->>AuthService: RefreshTokenAsync()
    AuthService->>Identity: Validate + Rotate RefreshToken
    AuthService->>JWT: Generate new JWT
    API-->>User: 200 OK {token, refreshToken}
```

### JWT Claims

| Claim                  | Source                 | Purpose                   |
| :--------------------- | :--------------------- | :------------------------ |
| `sub` (NameIdentifier) | User.Id                | User identification       |
| `role`                 | ASP.NET Identity Roles | RBAC authorization        |
| `station_id` | Active manager or staff assignment | Station-scoped operations |
| `StationId` | Legacy manager alias | Must match `station_id` when both appear |
| `jti`                  | New GUID per token     | Token uniqueness          |

### Session lifecycle and upgrade

The API keeps one refresh token hash per user. A new login replaces the previous refresh token. Clients must serialize refresh calls and persist both returned tokens together. A refresh token can be used once, including when two requests arrive concurrently. If the response is lost and the previous token has already been consumed, sign in again. An expired access token can accompany a valid refresh token.

Logout, password resets, lockouts, account deletion and changes to roles or station assignments invalidate earlier sessions. Protected requests and hub invocations check current account state. The driver dashboard, driver queue and location hubs also check subscriptions before private delivery. Reconnect protected hubs with a fresh access token after expiry. Anonymous route tracking remains public.

**Cutover requires signing in again.** Stop prior workers and API instances, verify the backup, run setup and restart the API. The migration discards legacy refresh credentials. Rolling back the schema cannot recover those credentials. Check client refresh behavior before rollout.

Use a single API instance for the in-memory connection registry. Before scaling out, provide shared delivery and revocation across instances and repeat the passive-delivery tests across nodes.

### Station access

Manager and staff sessions require a station claim that matches the current assignment. During migration either spelling is accepted. Missing, repeated, malformed, conflicting or stale claims invalidate the session.

Managers at either end can view a route and track an active trip on it. Only the origin station can change that direction or assign a vehicle to it. Managers can view and assign drivers and vehicles owned by their own station. Manager history includes only trips that departed from that station for a driver it currently owns. A driver's own history spans stations.

Passengers can submit a report by plate without looking up private driver details. The plate must identify one vehicle with an assigned driver at the same verified station. Reports stay with that station after transfers. Passengers can still edit pending reports, but cannot switch a report to another station. See [existing database rollout](CONTRIBUTING.md#station-ownership-on-existing-databases) before upgrading.

### Authorization Matrix

| Endpoint Group             | Admin | Manager | Staff | Driver | Passenger | Anonymous |
| :------------------------- | :---: | :-----: | :---: | :----: | :-------: | :-------: |
| Account (register, login)  |       |         |       |        |           |    ✅     |
| Admin (users, managers)    |  ✅   |         |       |        |           |           |
| Manager (CRUD, dashboard)  |       |   ✅    |       |        |           |           |
| Staff (check-in/out)       |       |         |  ✅   |        |           |           |
| Driver (location, history) |       |         |       |   ✅   |           |           |
| Reports (create)           |       |         |       |        |    ✅     |           |
| Reports (admin view)       |       |   ✅    |       |        |           |           |
| Routes (read)              |       |         |       |        |           |    ✅     |
| Stations (read)            |       |         |       |        |           |    ✅     |

---

## API Reference

### Account (`/api/v1/Account`)

| Method | Endpoint                  | Auth   | Description                 |
| :----- | :------------------------ | :----- | :-------------------------- |
| POST   | `/register-driver`        | —      | Register new driver         |
| POST   | `/register-passanger`     | —      | Register new passenger      |
| POST   | `/login`                  | —      | Login with phone + password |
| POST   | `/confirm-account`        | —      | Confirm with OTP            |
| POST   | `/resend-confirmation`    | —      | Resend OTP                  |
| POST   | `/forgot-password`        | —      | Initiate password reset     |
| POST   | `/verify-otp`             | —      | Verify reset OTP            |
| POST   | `/reset-password`         | —      | Set new password            |
| POST   | `/generate-new-jwt-token` | —      | Refresh JWT                 |
| POST   | `/logout`                 | Bearer | Revoke account sessions     |
| GET    | `/me`                     | Bearer | Get current user profile    |
| PATCH  | `/upload-photo`           | Bearer | Upload profile photo        |
| DELETE | `/delete-photo`           | Bearer | Remove profile photo        |
| DELETE | `/delete`                 | Bearer | Soft delete account         |

### Driver (`/api/v1/Driver`)

| Method | Endpoint                   | Auth    | Description               |
| :----- | :------------------------- | :------ | :------------------------ |
| GET    | `/{driverId}`              | Manager | Get driver by ID          |
| GET    | `/license/{licenseNumber}` | Manager | Get driver by license     |
| GET    | `/get-current-postion`     | Driver  | Get dashboard status      |
| GET    | `/get-driver-queue`        | Driver  | Get queue position        |
| POST   | `/end-trip`                | Driver  | End active trip           |
| GET    | `/history`                 | Driver  | Paginated trip history    |
| GET    | `/get-by-plate-number`     | Manager | Station-owned driver and vehicle |
| POST   | `/location`                | Driver  | Update GPS location       |
| GET    | `/location/{driverId}`     | Passenger, Admin, Manager | Active trip location and ETA. Managers must be at a route endpoint. |

### Staff (`/api/v1/Staff`)

| Method | Endpoint     | Auth  | Description           |
| :----- | :----------- | :---- | :-------------------- |
| POST   | `/check-in`  | Staff | QR scan → join queue  |
| POST   | `/check-out` | Staff | QR scan → create trip |

Staff and managers can check a vehicle in at either end of its assigned line when an outbound route and queue exist there. A matching arrival closes the incoming trip in the same transaction. A trip from another line stays open.

Only staff at the departure station can check out a vehicle. The API verifies the current account and station before committing. It requires an active entry for the same driver, vehicle and outbound queue. Concurrent scans can start only one trip. The server selects the direction and fare from the gate station. Clients send only `qrCode`.

### Manager (`/api/v1/Manager`)

| Method | Endpoint                     | Auth    | Description                |
| :----- | :--------------------------- | :------ | :------------------------- |
| POST   | `/add-driver`                | Manager | Register driver to station |
| POST   | `/add-microbus`              | Manager | Add microbus               |
| PUT    | `/update-microbus/{id}`      | Manager | Update microbus            |
| DELETE | `/delete-microbus/{id}`      | Manager | Remove microbus            |
| POST   | `/assign-driver-microbus`    | Manager | Link driver ↔ microbus     |
| GET    | `/dashboard/overview`        | Manager | Station dashboard stats    |
| GET    | `/station-drivers`           | Manager | Paginated drivers          |
| POST   | `/station-staff`             | Manager | Add staff member           |
| PUT    | `/station-staff/{id}`        | Manager | Update staff               |
| DELETE | `/station-staff/{id}`        | Manager | Remove staff               |
| GET    | `/station-staff`             | Manager | Paginated staff            |
| GET    | `/export-station-data`       | Manager | Excel: trips by date range |
| GET    | `/export-station-drivers`    | Manager | Excel: all station drivers |
| GET    | `/export-station-routes`     | Manager | Excel: all station routes  |
| GET    | `/export-station-microbuses` | Manager | Excel: all microbuses      |
| GET    | `/export-reports`            | Manager | Excel: reports             |
| POST   | `/check-in`                  | Manager | QR scan (manager role)     |
| GET    | `/trips/overdue?page=1`      | Manager | Pending reviews, 50 per page |
| POST   | `/trips/{tripId}/extend`     | Manager | Grant one extension |
| POST   | `/trips/{tripId}/confirm`    | Manager | Verify completion |
| POST   | `/trips/{tripId}/cancel`     | Manager | Record an interrupted trip |
| GET    | `/{driverId}/driver-history` | Manager | Own drivers and local departures |

### Routes (`/api/v1/Routes`)

| Method | Endpoint                        | Auth    | Description                    |
| :----- | :------------------------------ | :------ | :----------------------------- |
| GET    | `/`                             | —       | All routes (location data)     |
| GET    | `/all`                          | Manager | Incoming and outgoing routes   |
| GET    | `/{routeId}`                    | Manager | Route details at either endpoint |
| GET    | `/destinations`                 | —       | Destinations from a station    |
| GET    | `/{routeId}/summary`            | —       | Route summary (fare, distance) |
| GET    | `/{routeId}/station-microbuses` | —       | Available microbuses           |
| GET    | `/{routeId}/on-the-way`         | —       | Incoming microbuses            |
| GET    | `/route`                        | —       | OSRM route between coordinates |
| POST   | `/add-route`                    | Manager | Create route                   |
| PATCH  | `/update-route`                 | Manager | Update route                   |
| DELETE | `/delete-route`                 | Manager | Delete route                   |

### Stations (`/api/v1/Stations`)

| Method | Endpoint                   | Auth  | Description                        |
| :----- | :------------------------- | :---- | :--------------------------------- |
| GET    | `/`                        | —     | All stations                       |
| GET    | `/{id}`                    | —     | Station by ID                      |
| GET    | `/nearest`                 | —     | Nearest station (lat, lng, mode)   |
| GET    | `/{id}/details-with-route` | —     | Station + route from user location |
| GET    | `/route-between`           | —     | Route between two stations         |
| POST   | `/`                        | Admin | Add station                        |
| PUT    | `/{id}`                    | Admin | Update station                     |
| DELETE | `/{id}`                    | Admin | Delete station                     |

### Reports (`/api/v1/Report`)

| Method | Endpoint             | Auth      | Description                  |
| :----- | :------------------- | :-------- | :--------------------------- |
| POST   | `/`                  | Passenger | File complaint               |
| GET    | `/`                  | Passenger | My reports (paginated)       |
| GET    | `/{id}`              | Passenger | Report details               |
| PUT    | `/{id}`              | Passenger | Update report                |
| DELETE | `/{id}`              | Passenger | Delete report                |
| GET    | `/reasons`           | —         | Available report reasons     |
| GET    | `/admin/all`         | Manager   | All reports for station      |
| GET    | `/admin/{id}`        | Manager   | Report detail (manager view) |
| PATCH  | `/admin/{id}/status` | Manager   | Update report status         |

### Admin (`/api/v1/Admin`)

| Method | Endpoint                 | Auth  | Description                |
| :----- | :----------------------- | :---- | :------------------------- |
| POST   | `/add-manager`           | Admin | Create station manager     |
| GET    | `/users`                 | Admin | All users (paginated)      |
| GET    | `/users/{id}`            | Admin | User by ID                 |
| POST   | `/users/{id}/lock`       | Admin | Lock account               |
| POST   | `/users/{id}/unlock`     | Admin | Unlock account             |
| DELETE | `/managers/{id}`         | Admin | Delete manager             |
| PUT    | `/managers/{id}/station` | Admin | Reassign manager's station |

---

## SignalR Real-Time Hubs

### Hub Endpoints

| Hub                   | Path                      | Auth         | Purpose                       |
| :-------------------- | :------------------------ | :----------- | :---------------------------- |
| `DriverQueueHub`      | `/hubs/driver-queue`      | Driver (JWT) | Queue position updates        |
| `DriverDashboardHub`  | `/hubs/driver-dashboard`  | Driver (JWT) | Status change notifications   |
| `LocationTrackingHub` | `/hubs/location-tracking` | —            | Live GPS tracking             |
| `RouteTrackingHub`    | `/hubs/route-tracking`    | —            | Route-level live counts + ETA |

### SignalR Event Flow

```mermaid
sequenceDiagram
    participant Driver
    participant API
    participant LocationService
    participant OSRM
    participant RouteTrackingHub
    participant Passengers

    Driver->>API: POST /driver/location {lat, lng}
    API->>LocationService: UpdateDriverLocationAsync()
    LocationService->>LocationService: Haversine distance check (>30m?)

    alt Distance > 30 meters
        LocationService->>OSRM: GetRouteAsync(driver to destination)
        OSRM-->>LocationService: {distance, duration, polyline}
        LocationService->>RouteTrackingHub: BroadcastRouteUpdate()
        RouteTrackingHub-->>Passengers: "ReceiveRouteUpdate" {counts, ETA}
        LocationService->>LocationService: Cache in IMemoryCache
    else Distance ≤ 30 meters
        LocationService->>LocationService: Skip (driver stationary)
    end
```

---

## Background Jobs

| Job                    | Schedule                     | Description                                                  |
| :--------------------- | :--------------------------- | :----------------------------------------------------------- |
| **Daily Queue Reset**  | Midnight in `Africa/Cairo` | Resets counters only for empty queues. Waiting drivers keep their order and join times. |
| **Trip overdue check** | At the estimated arrival time | Marks the specific trip overdue once if it is still open. |
| **Trip reconciliation** | Every five minutes | Recovers missed schedules, sends due reminders and releases expired trips. |

### Trip deadlines and review

Checkout saves an estimated arrival time using 30 km/h and schedules a trip-specific check after commit. Drivers can end a trip manually. Checking the same driver and bus into the destination's outbound queue also completes it. If the return route is missing, the driver can still finish manually.

| Time | Effect on an open trip |
| --- | --- |
| Estimated arrival | Flag the trip as overdue. It remains active and appears in the departure manager's review list. |
| 30 minutes past arrival estimate | Remind the driver once. |
| Estimated arrival plus the greater of two hours or the original estimated duration | Set `Expired` (4), record `EndedAt` and reason `Timeout`, release the driver and vehicle, and clear live tracking. |

A 15 km trip expires 2½ hours after checkout. A 90 km trip expires after 6 hours. Reconciliation acts on the next run, so allow up to five minutes under normal operation. After downtime, a trip past its cutoff expires without a burst of old alerts. The driver dashboard emits `TripAlert` with `tripId`, `stage` (`Overdue`, `Reminder` or `Expired`) and `expiresAt`. SignalR delivery is best effort. Refresh the dashboard after reconnecting to see the current state.

The departure station manager can review open overdue trips and unresolved expired trips at `GET /api/v1/Manager/trips/overdue`. Post `{"reason":"Traffic","extensionMinutes":60}` to `/api/v1/Manager/trips/{tripId}/extend` before the cutoff. One extension of 1–120 minutes moves the cutoff and preserves the original ETA. For `/confirm` or `/cancel`, send only a reason of 1–500 characters. Both decisions are final. The API records the actor, time and reason for each action. Confirming an expired trip preserves its closure time and records the later review separately. Only completed trips count toward completed totals and earnings.

The migration calculates expiry from stored timestamps. Older active trips without an ETA get a two-hour review window from migration and keep their ETA unknown. Check the backlog before starting workers. The rollback guard stops schema downgrade if it would lose an expiry or review record. Use a verified backup in that case.

```sql
SELECT Id, DriverId, MicrobusId, StationId, Status, StartedAt, ExpectedEndAt, ExpiresAt, OverdueAt
FROM dbo.Trips
WHERE Status = 4 OR (Status = 1 AND (ExpectedEndAt IS NULL OR ExpectedEndAt <= SYSUTCDATETIME()))
ORDER BY StartedAt;
```

Before upgrading a supported database, pause writers and old workers, verify a restorable backup and inventory open trips, scheduled jobs and retries. The migration stops on multiple started trips for a driver or vehicle. Resolve conflicts from verified records. After setup, start compatible workers and check reconciliation. Legacy `EndTripAsync(driverId)` jobs log and return without changing trips. Keep that handler until pending jobs and retries have drained. On rollback, keep workers stopped while restoring the matching application and database together.

---

## Key Engineering Decisions

### AES-GCM Encrypted QR Tokens

Gate scans accept the existing AES-GCM format. The presented code must match the vehicle's current stored code exactly and remain unexpired. The driver must have a confirmed, eligible driver account. The vehicle must be active and assigned to that driver, with matching verified station ownership. The encoded route identifies the assigned line. At the other endpoint, the gate uses the reverse route's ID, fare and distance. A missing return route leaves the trip and queue unchanged.

The owning manager issues and distributes replacement codes through `POST /api/v1/Manager/assign-driver-microbus`. The response contains the new code in `data`. Keep it out of logs. Each successful issuance immediately invalidates the previous code.

| Manager action | Result |
| --- | --- |
| Send the same `microbusId` and `driverId` | Replace the code without changing the assignment. Distribute the new code before the next scan. |
| Change drivers | Send the new `driverId` and set `expectedPreviousDriverId` to the current driver. Both drivers must belong to the vehicle's station. A stale assignment cannot overwrite a newer one. |
| Change the route or plate | The old code is revoked. Request and distribute a new code using the same assignment. |
| Deactivate or soft-delete the bus | The code is revoked. Reactivation requires a new code. |

Finish the trip or clear the active queue entry before changing the driver or route. A manager may assign a driver before activation, but the QR cannot be used until the driver confirms the account.

### OSRM-Powered ETA with Return Trip Caching

GPS updates trigger OSRM routing queries. Return trip durations are cached (4 hours TTL) to minimize API calls. Updates under 30m are silently dropped via Haversine formula.

### Bidirectional Route Notifications

When a bus checks in/out, both departure and arrival route subscriber groups receive live count updates via `SignalRRouteTrackingNotificationService`.

### Soft Delete with Phone Namespacing

Deleted accounts have their phone prefixed with `DELETED_{userId}_`, freeing the number for reuse while preserving audit trail.

### Standardized API Response Envelope

Every endpoint returns `ApiResponse` / `ApiResponseWithData<T>` through `ApiResponseFactory`, ensuring consistent error handling across all clients.

### Global Exception Handling + Security Headers

`ExceptionHandlingMiddleware` catches all unhandled exceptions, applies security headers (`X-Content-Type-Options`, `X-XSS-Protection`, `X-Frame-Options`), and returns localized error messages.

---

## WhatsApp Integration

```mermaid
sequenceDiagram
    participant Backend
    participant Sender as WhatsApp Sender<br/>(ASP.NET Core)
    participant Service as WhatsApp Service<br/>(Node.js)
    participant WhatsApp as WhatsApp Web

    Backend->>Sender: POST /api/whatsapp/send {number, message}<br/>Header: x-node-token
    Sender->>Sender: Log message to SQL Server
    Sender->>Service: POST /send {number, message}
    Service->>WhatsApp: client.sendMessage()
    WhatsApp-->>Service: Delivery confirmation
    Service-->>Sender: 200 OK
    Sender->>Sender: Update delivery status
    Sender-->>Backend: 200 OK
```

See [`whatsapp-sender/README.md`](../whatsapp-sender/README.md), [`whatsapp-service/README.md`](../whatsapp-service/README.md), and [`whatsapp-client/README.md`](../whatsapp-client/README.md) for full documentation.

---

## Docker Deployment

```yaml
# docker-compose.yml — 4 services
services:
  sqlserver: # SQL Server 2022 (internal-only, healthcheck via SQLCMDPASSWORD, volume sqlserver-data)
  provision: # One-shot initializer (--provision-database) after sqlserver is healthy
  migrate:   # One-shot EF Core migration and seed (--migrate-and-seed) after provision succeeds
  api:       # ASP.NET Core 10 (non-root user app) → 127.0.0.1:${API_PORT:-5000}:8080
```

```mermaid
graph LR
    PROV["provision (--provision-database)"] -->|sa + wasla_migrator| SQL["sqlserver (internal :1433)"]
    MIG["migrate (--migrate-and-seed)"] -->|wasla_migrator db_owner| SQL
    API["api (127.0.0.1:5000)"] -->|wasla_app DML only| SQL
    MIG -.->|depends on completion| PROV
    API -.->|depends on completion| MIG
    SQL ---|healthcheck| SQL
```

- **Least-privilege database roles:** `MSSQL_SA_PASSWORD` is passed only to `sqlserver` and the one-shot `provision` service. `provision` creates `SmartMicrobusDb` (if absent), creates `wasla_migrator` (`db_owner` on `SmartMicrobusDb` only) and `wasla_app` (DML-only `SELECT`/`INSERT`/`UPDATE`/`DELETE` on `dbo` and `HangFire`), initializes Hangfire tables once via `wasla_migrator`, and verifies dedicated login credentials on reruns without resetting passwords or dropping data.
- The `migrate` service uses `wasla_migrator` and an exclusive SQL session lock. After checking migration history and applying pending migrations it seeds Identity and report reasons in a separate transaction. Only this service receives bootstrap credentials.
- The API runs as non-root `app` with the restricted `wasla_app` login. It binds to loopback and persists uploads and Data Protection keys in separate volumes.

---

## Getting Started

### Prerequisites

- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (with Docker Compose v2)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (for standalone local development)

### 1. Clone & Configure `.env`

```bash
git clone https://github.com/Ibrahim-Hassan74/GraduationProject.git
cd GraduationProject
cp .env.example .env
```

Set distinct strong passwords for all three SQL logins, along with the JWT key, QR key and WhatsApp token described in `.env.example`.

For the first admin, verify phone ownership before supplying `WASLA_BOOTSTRAP_PHONE` (201 followed by nine digits), `WASLA_BOOTSTRAP_NAME` and `WASLA_BOOTSTRAP_PASSWORD`. Setup marks that phone as confirmed without sending an OTP.

Supply `WASLA_REPORT_REASONS_JSON` as a single-quoted JSON array of objects with a stable positive integer `Id` and unique `NameAr` and `NameEn` labels of 1–200 characters. Use approved entries for every deployment. Setup adds missing reasons and rejects conflicting IDs or labels. It preserves historical report links.

`.env` is ignored by Git and excluded from Docker build contexts. Check AutoMapper 16 licensing requirements before deploying and set `AUTOMAPPER_LICENSE_KEY` if your deployment requires a license key.

> **Existing SQL Server volumes:** If you reuse an existing `sqlserver-data` volume, you must keep the original `MSSQL_SA_PASSWORD` (as well as the original `WASLA_APP_PASSWORD` and `WASLA_MIGRATOR_PASSWORD`). The `provision` service never resets existing login passwords or drops data, and fails fast if supplied credentials do not match the existing volume.

### 2. First Setup & Start Stack

Build and start the full stack in order (healthy `sqlserver` → `provision` → `migrate` → `api`):

```bash
docker compose up -d --build
```

You can also run each one-shot setup step explicitly before starting the runtime API:

```bash
docker compose run --rm provision
docker compose run --rm migrate
docker compose up -d api
```

### 3. Database setup and recovery

After the first successful setup, clear the three `WASLA_BOOTSTRAP_*` values, keep the catalog and recreate the setup container with `docker compose up -d`. Reruns preserve existing passwords, lockouts and memberships. Setup refuses to promote another account.

Use `docker compose ps -a` and `docker compose logs provision migrate api` to inspect failures. A failed seed rolls back its transaction. Completed schema migrations remain applied. Correct the inputs and rerun `docker compose up -d`. Compose blocks dependent startup on failure. Stop existing writers and workers before an upgrade.

Fresh databases and recognized migration histories at or beyond `20260621120645_FixRelationBetweenManagerAndStation` are supported. For earlier, incomplete or unknown histories, stop and review station mappings on a restored backup. Never edit EF history just to pass the check.

Outside Compose, the two setup commands target `SmartMicrobusDb` on `WASLA_DB_SERVER` (default `sqlserver`). Run the API DLL with `--provision-database` using the three SQL passwords. Then run it with `--migrate-and-seed` using the migrator password, catalog and first-run admin inputs. Set `ConnectionStrings__DefaultConnection` separately for the runtime login.

Before starting HTTP and jobs, the API checks the Hangfire schema, exact EF history, application tables, all six roles, a confirmed admin with a password and a valid report reason. The daily reset remains scheduled at midnight in `Africa/Cairo`. The offline `--validate-config` command only checks configuration.

Each directed route has an origin queue. Create the return direction separately with its own fare and distance. The migration adds missing origin queues and preserves their existing order. It rejects misplaced queues, inconsistent membership, duplicate active drivers or vehicles and tied positions. Resolve these from verified records before retrying. Deleting an unused route removes its empty queue. Queue history, assigned vehicles and trips block deletion.

### 4. Open Swagger

Navigate to **http://127.0.0.1:5000/swagger** (or your configured `API_PORT`).

---

## Environment Variables

### Configuration Paths, Precedence, and Validation

Use [`SmartMicrobus.API/Configurations/appsettings.example.json`](SmartMicrobus.API/Configurations/appsettings.example.json) as a template. Set a SQL Server connection with an explicit database, a random JWT key of at least 32 UTF-8 bytes and a separate Base64-encoded 16, 24 or 32-byte AES key. Specify whole minutes between 1 and 43,200 for JWTs and between 1 and 525,600 for refresh tokens. The OSRM route prefix must end in `/` with no query or fragment.

The API excludes both root and `Configurations/` settings files from build and publish output. Mount files explicitly when deploying and restart after changing settings.

All configuration JSON files are optional and load in the following precedence order (later sources override earlier ones):

1. `appsettings.json` (content root, optional)
2. `appsettings.{EnvironmentName}.json` (content root, optional)
3. `Configurations/appsettings.json` (legacy path under content root, optional)
4. `Configurations/appsettings.{EnvironmentName}.json` (legacy path under content root, optional)
5. User Secrets (Development only, when configured)
6. Environment variables (use `__` for nested keys, e.g. `ConnectionStrings__DefaultConnection`, `Jwt__Key`, `Jwt__Audiences__0`, `QrToken__AesKey`, `Osrm__BaseUrl`, `CustomWhatsApp__ApiUrl`, `CustomWhatsApp__Token`)
7. Command-line arguments (highest precedence)

Startup validates required keys before registering database or Hangfire services and reports invalid field names only (never values or secrets). CLI maintenance modes (`--provision-database`, `--migrate-and-seed`, and `--validate-config`) are mutually exclusive. To validate configuration and exit immediately without starting the server or connecting to the database:

```bash
dotnet run --project SmartMicrobus.API -- --validate-config
```

Or against a published binary:

```bash
dotnet SmartMicrobus.API.dll --validate-config
```

After a Release build, run `pwsh -File tests/StartupConfiguration.Tests.ps1` with PowerShell 7.3 or later to exercise validation and precedence without a database.

| Variable                                | Default                                               | Description                                                                        |
| :-------------------------------------- | :---------------------------------------------------- | :--------------------------------------------------------------------------------- |
| `MSSQL_SA_PASSWORD`                     | *(required, no default)*                              | SQL Server `sa` password (passed only to `sqlserver` and `provision`)              |
| `WASLA_APP_PASSWORD`                    | *(required, no default)*                              | Runtime `wasla_app` password (passed to `provision` and `api`; DML-only)           |
| `WASLA_MIGRATOR_PASSWORD`               | *(required, no default)*                              | Migrator `wasla_migrator` password (passed to `provision` and `migrate`; `db_owner` on DB) |
| `WASLA_BOOTSTRAP_PHONE`                 | *(required on first setup; removable on rerun)*       | Approved normalized Egyptian admin mobile (`201` + 9 digits; passed only to `migrate`) |
| `WASLA_BOOTSTRAP_NAME`                  | *(required on first setup; removable on rerun)*       | Initial admin display name (1-200 chars; passed only to `migrate`)                 |
| `WASLA_BOOTSTRAP_PASSWORD`              | *(required on first setup; removable on rerun)*       | Initial admin password (min 8 chars, upper/lower/digit; passed only to `migrate`)  |
| `WASLA_REPORT_REASONS_JSON`             | *(required, no default)*                              | Approved JSON array `[{"Id":1,"NameAr":"...","NameEn":"..."}]` (passed only to `migrate`) |
| `JWT_KEY`                               | *(required, no default)*                              | JWT signing key (at least 32 UTF-8 bytes, distinct from `QR_TOKEN_AES_KEY`)        |
| `QR_TOKEN_AES_KEY`                      | *(required, no default)*                              | Base64-encoded 16, 24, or 32-byte AES key (distinct from `JWT_KEY`)                |
| `CUSTOM_WHATSAPP_TOKEN`                 | *(required, no default)*                              | WhatsApp gateway header token                                                      |
| `API_PORT`                              | `5000`                                                | Loopback host port bound on `127.0.0.1`                                            |
| `ASPNETCORE_ENVIRONMENT`                | `Production`                                          | Runtime environment                                                                |
| `JWT_ISSUER`                            | `https://api.wasla.example.com`                       | JWT issuer (`Jwt__Issuer`)                                                         |
| `JWT_AUDIENCE_0` / `JWT_AUDIENCE_1`     | `https://app.wasla.example.com` / `https://dashboard.wasla.example.com` | JWT audiences (`Jwt__Audiences__0` / `__1`)                                        |
| `JWT_EXPIRATION_MINUTES`                | `60`                                                  | Access token lifetime in minutes                                                   |
| `REFRESH_TOKEN_EXPIRATION_MINUTES`      | `10080`                                               | Standard refresh token lifetime in minutes                                         |
| `REFRESH_TOKEN_LONG_EXPIRATION_MINUTES` | `43200`                                               | Extended refresh token lifetime in minutes                                         |
| `OSRM_BASE_URL`                         | `https://router.project-osrm.org/route/v1/`           | OSRM route base URL (trailing `/` required)                                        |
| `CUSTOM_WHATSAPP_API_URL`               | `https://whatsapp.wasla.example.com/api/whatsapp/send` | WhatsApp gateway endpoint URL                                                      |
| `AUTOMAPPER_LICENSE_KEY`                | *(optional, empty)*                                   | Optional AutoMapper 16 license key (`AutoMapper__LicenseKey`); check AutoMapper licensing requirements before deploying |
| `ConnectionStrings__DefaultConnection`  | *(standalone only)*                                   | Explicit SQL Server connection string when running outside Docker Compose          |
| `Hangfire__PrepareSchemaIfNecessary`    | `true` (`false` in Compose)                           | Whether the API initializes Hangfire tables on startup                             |

---

## Project Structure

```
GraduationProject/
├── SmartMicrobus.API/
│   ├── Controllers/          # 11 API controllers (versioned v1)
│   │   ├── Admin/            # AdminController (user/manager management)
│   │   ├── AccountController # Auth (register, login, OTP, JWT refresh)
│   │   ├── DriverController  # Driver operations + GPS
│   │   ├── StaffController   # QR check-in/out
│   │   ├── ManagerController # Station CRUD + exports + dashboard
│   │   ├── RoutesController  # Route CRUD + OSRM queries
│   │   ├── StationsController# Station CRUD + nearest station
│   │   ├── ReportController  # Complaint management
│   │   ├── MicrobusController# Microbus queries
│   │   └── FavoriteRoutesController # Passenger favorites
│   ├── Hubs/                 # 4 SignalR WebSocket hubs
│   ├── Realtime/             # 4 notification service implementations
│   ├── Middleware/           # ExceptionHandling + HangfireTokenCookie
│   └── Filters/              # Hangfire authorization and OpenAPI
├── SmartMicrobus.Core/
│   ├── Domain/
│   │   ├── Entities/         # 16 domain entities
│   │   ├── IdentityEntities/ # ApplicationUser, ApplicationRole
│   │   └── Options/          # Configuration POCOs
│   ├── Services/             # 10 service implementation directories
│   ├── ServiceContracts/     # 11 interface directories
│   ├── DTO/                  # 86 data transfer objects (13 categories)
│   ├── Enums/                # 15 enumerations
│   ├── RepositoryContracts/  # Repository interfaces
│   └── Helper/               # ApiResponse, Pagination, GeoValidator
├── SmartMicrobus.Infrastructure/
│   ├── Repository/           # 17 repository implementations + UnitOfWork
│   └── Data/                 # ApplicationDbContext + Migrations
├── Dockerfile                # Multi-stage build (non-root app user)
├── docker-compose.yml        # API + Provisioner + SQL Server
├── .env.example              # Compose environment template (empty secrets)
└── .dockerignore
```

---

## Repository Pattern

The system uses **17 specialized repositories** coordinated through a **Unit of Work**:

| Repository                | Key Operations                                    |
| :------------------------ | :------------------------------------------------ |
| `DriverRepository`        | Lookup by license, plate number, station scoping  |
| `MicrobusRepository`      | Assignment, pagination with filters               |
| `QueueItemRepository`     | Position management, status transitions           |
| `QueueRepository`         | Queue creation per route, daily reset             |
| `RouteRepository`         | Spatial queries, bidirectional lookup             |
| `TripRepository`          | History with date range, driver-scoped queries    |
| `StationRepository`       | Nearest station (OSRM), spatial Point storage     |
| `ReportRepository`        | Status filtering, station-scoped queries          |
| `FavoriteRouteRepository` | Passenger favorites toggle                        |
| `UserRepository`          | Paginated user listing, role filtering            |
| `StaffRepository`         | Station-scoped staff management                   |
| `GenericRepository<T>`    | Base CRUD with EF Core Include support            |
| `UnitOfWork`              | `CompleteAsync()` + `ExecuteInTransactionAsync()` |

---

## License

This project was built as a graduation project at the Faculty of Computers and Information, Minia University.
