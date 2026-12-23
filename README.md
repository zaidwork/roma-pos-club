# ☕ Tabler - Modern Hybrid POS & Real-Time Restaurant Management System

<div align="center">

![Platform](https://img.shields.io/badge/Platform-Windows_Desktop_%2B_Mobile_PWA-blue?style=for-the-badge&logo=windows)
![.NET Version](https://img.shields.io/badge/.NET-10.0_%7C_WPF-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![Frontend](https://img.shields.io/badge/Waiter_App-React_18_%2B_Vite_%2B_Tailwind-61DAFB?style=for-the-badge&logo=react&logoColor=black)
![Database](https://img.shields.io/badge/Storage-SQLite_(WAL_Engine)_%2B_Supabase_Cloud-3ECF8E?style=for-the-badge&logo=supabase&logoColor=white)
![Architecture](https://img.shields.io/badge/Architecture-Offline--First_MVVM-FF6F00?style=for-the-badge)
![License](https://img.shields.io/badge/License-Proprietary-red?style=for-the-badge)

<p align="center">
  <b>A production-grade, offline-first Point of Sale (POS) and inventory control suite paired with a real-time mobile waiter PWA. Engineered for mission-critical reliability, instant order dispatching, and zero-latency performance even on entry-level hardware.</b>
</p>

[English](#-overview-english) • [العربية](#-نظرة-عامة-باللغة-العربية) • [System Architecture](#-system-architecture) • [Key Features](#-core-capabilities) • [Hardware Optimization](#-engineering-highlights--low-spec-optimization) • [Quick Start](#-quick-start--installation)

---

</div>

## 🌐 Overview (English)

**Tabler** is an enterprise-ready, hybrid Point of Sale (POS) and restaurant operations platform. It combines a robust **C# / WPF desktop application** that runs 100% offline with zero external dependencies, and a lightweight **React PWA mobile app** for table-side ordering by waitstaff. 

All orders and table states sync seamlessly across devices using a bi-directional cloud layer powered by **Supabase Realtime WebSockets**, falling back gracefully to local SQLite persistence whenever network connectivity is lost.

---

## 🇸🇦 نظرة عامة (باللغة العربية)

**Tabler** هو نظام متكامل ومتقدم لإدارة نقاط البيع (POS) والمطاعم والكافيهات. يجمع النظام بين تطبيق سطح مكتب فائق السرعة مبني بلغة **#C** وإطار عمل **WPF** يعمل بنظام **Offline-First** (دون الحاجة لاتصال بالإنترنت بنسبة 100%)، وبين تطبيق ويب تقدمي (**PWA**) مخصص لهواتف طاقم الصالة والجارسونات مبني بـ **React & TailwindCSS** لمزامنة طلبات الطاولات وحالتها لحظياً عبر **Supabase Realtime**.

---

## 🏗️ System Architecture

```mermaid
graph TD
    subgraph Local POS Station [Windows Cashier Station - Celeron/Core iX]
        WPF[WPF Desktop Application - .NET 10]
        MVVM[MVVM Architecture - CommunityToolkit]
        SQLite[(Local SQLite Database\nWAL Mode + Memory-Mapped I/O)]
        Thermal[ESC/POS Thermal Printing Engine\nReceipt, Bar & Kitchen Routers]
        
        WPF --> MVVM
        MVVM <--> SQLite
        MVVM --> Thermal
    end

    subgraph Cloud Synchronization Layer [Cloud Sync Service]
        SyncService[C# Background Sync Worker]
        Supabase[(Supabase Cloud Database\nPostgreSQL & Realtime Channels)]
        
        MVVM <--> SyncService
        SyncService <-->|Non-Blocking Async / WebSockets| Supabase
    end

    subgraph Mobile Waitstaff Fleet [Mobile / Tablet PWA]
        WaiterApp[Garson Web App - React 18 + Vite]
        PWAFeatures[PWA Service Worker + Audio Alerts + Offline Cache]
        
        WaiterApp --> PWAFeatures
        WaiterApp <-->|Real-Time Push & Pull| Supabase
    end
```

---

## ⚡ Core Capabilities

### 1. 🖥️ Mission-Critical Desktop POS
* **Table & Floor Management:** Interactive visual layout supporting multi-floor zones with dynamic status indicators (Available, Occupied, Billing, Cleaning).
* **High-Speed Ordering:** Split-second item dispatching with custom modifiers, dynamic sizes, add-on options, and order notes.
* **Smart Bill Splitting:** Flexible split-bill mechanism allowing guests to pay per-item or split totals evenly across multiple payment methods (Cash, Card, Debt).
* **Multi-Route Printing:** ESC/POS direct thermal printing routing items dynamically to designated kitchen stations, beverage bars, or cashier receipt printers.

### 2. 📱 Real-Time Waiter PWA (`garson`)
* **Instant Table-Side Ordering:** Responsive, touch-optimized UI built with React 18 and Tailwind CSS for instant order creation from any mobile phone or tablet.
* **Live Sync via Supabase:** Tables update automatically on the cashier screen in real time as waiters take orders in the dining area.
* **Audio Notifications:** Integrated sound notifications alerting staff to status changes, kitchen readiness, and table calls.
* **Offline-Resilient:** Caches categories and products locally so order-taking continues uninterrupted during network dropouts.

### 3. 📦 Recipe-Based Automated Inventory
* **Automated Stock Deduction:** Links every product sold to raw inventory recipes (e.g., deducting 18g of espresso beans and 180ml of milk per Cappuccino).
* **Low-Stock Alerts:** Real-time visual and threshold warnings when ingredients drop below safety limits.
* **Wastage & Adjustment Tracking:** Full audit logging for manual inventory adjustments, deliveries, and spoiled stock.

### 4. 💰 Financial Auditing, Shifts & Debts
* **Shift Management:** Cash drawer tracking with opening float, mid-shift payouts/expenses, and end-of-shift cash reconciliation reports.
* **Customer Debt Ledger:** Comprehensive debtor management with installment payment logs, credit limits, and statement exports.
* **Detailed Reporting:** Daily, weekly, and monthly revenue analytics, profit margins, category distributions, and tax breakdown reports.

---

## 🚀 Engineering Highlights & Low-Spec Optimization

The system is deliberately engineered to run smoothly on budget and legacy point-of-sale hardware (such as **Intel Celeron J1900 with 4GB RAM** common in restaurant kiosks):

* **SQLite WAL & Memory-Mapped I/O:** Configured with `PRAGMA journal_mode=WAL`, `PRAGMA synchronous=NORMAL`, and `mmap_size=268435456` for ultra-fast, concurrent non-blocking reads and writes.
* **Garbage Collector Tuning:** Optimized with `.NET Non-Server GC` and `ConcurrentGarbageCollection` to minimize frame stutter and UI latency during peak rush hours.
* **Self-Healing Data Layer:** Automatic database integrity verification, auto-backup before connection initialization, and self-migration from legacy directories.
* **Fail-Safe Cloud Sync:** Non-blocking background worker that synchronizes table and order events to Supabase asynchronously without freezing UI threads.

---

## 📂 Repository Structure

```
Tabler/
├── App.xaml / App.xaml.cs       # Application lifecycle, startup, and global styles
├── DoubleShoter.csproj          # .NET 10 WPF project configuration
├── DoubleShoter_Setup.iss       # Inno Setup 1-click automated installer script
├── build_installer.ps1          # Automated build & packaging script
├── supabase_schema.sql          # Complete Supabase PostgreSQL schema & realtime policies
│
├── DataAccess/                  # Database management, migrations, and SQLite helpers
│   └── DatabaseHelper.cs        # SQLite WAL connection manager, caching, and auto-backups
│
├── Helpers/                     # System utilities, settings, audio, and path helpers
│   ├── AppPaths.cs              # Safe LocalAppData directory management
│   ├── SettingsHelper.cs        # POS configuration & printer settings
│   └── ToastManager.cs          # Native non-intrusive notification manager
│
├── Models/                      # Clean entity models (Order, Product, Table, Inventory, Debt...)
│
├── Services/                    # Core business logic services
│   └── SupabaseSyncService.cs   # Background bi-directional WebSocket cloud synchronizer
│
├── ViewModels/                  # MVVM ViewModels with observable properties and commands
│   ├── POSViewModel.cs          # Active sales, order building, and bill settlement
│   ├── AdminViewModel.cs        # Inventory, products, categories, recipes, and users
│   └── ReportsViewModel.cs      # Financial analytics, shift closures, and audit logs
│
├── Views/                       # Clean XAML Views, custom dialogs, and receipt templates
│
└── garson/                      # Mobile Waiter Web App (PWA)
    ├── package.json             # React 18, Vite, Supabase JS, Lucide icons, Tailwind
    ├── vite.config.js           # Vite development and bundle configuration
    ├── .env.example             # Template for Supabase URL and Anon Key
    └── src/                     # Waiter UI components, audio cues, and realtime listeners
```

---

## 💻 Quick Start & Installation

### Prerequisites
* [.NET SDK 10.0](https://dotnet.microsoft.com/download) (or .NET 8.0+)
* [Node.js](https://nodejs.org/) (v18+) for the mobile waiter app
* Windows 10 / 11

### 1. Running the Desktop POS Station
```bash
# Clone the repository
git clone https://github.com/zaidwork/Tabler.git
cd Tabler

# Restore dependencies
dotnet restore

# Run the POS system
dotnet run
```

### 2. Running the Mobile Waiter App (`garson`)
```bash
cd garson

# Install dependencies
npm install

# Copy example environment variables & configure Supabase
cp .env.example .env

# Run local development server
npm run dev
```

### 3. Default Testing Accounts
* **Admin PIN:** `1234` (Full access: POS, Inventory, Menu Recipes, Reports, and System Settings)
* **Cashier PIN:** `5678` (Dedicated POS operational access and shift opening/closing)

---

## 🔒 Security & Privacy Notice

* All hardcoded database credentials, private API keys, and sensitive tokens have been sanitized.
* Configuration is managed cleanly via `app_settings.json` in user `%LocalAppData%` and environment variables.
* The system operates in **Zero-Cloud Dependency Mode** by default and only enables cloud sync when credentials are explicitly configured by the system administrator.

---

## 👨‍💻 Author & Maintainer

**Zaid Bashar Daraghmeh**  
* Full-Stack & Systems Engineer  
* GitHub: [@zaidwork](https://github.com/zaidwork)  
* Email: [zaidbashardaraghmeh@gmail.com](mailto:zaidbashardaraghmeh@gmail.com)

---

<div align="center">
  <sub>Built with precision for hospitality operations. Powered by .NET and Modern Web Technologies.</sub>
</div>
