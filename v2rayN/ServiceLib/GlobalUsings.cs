global using System.Collections.Concurrent;
global using System.Collections.ObjectModel;
global using System.Collections.Specialized;
global using System.ComponentModel;
global using System.Diagnostics;
global using System.Net;
global using System.Net.NetworkInformation;
global using System.Net.Sockets;
global using System.Reflection;
global using System.Runtime.InteropServices;
global using System.Runtime.Versioning;
global using System.Security.Cryptography;
global using System.Text;
global using System.Text.Encodings.Web;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Text.Json.Serialization;
global using System.Text.RegularExpressions;
global using ReactiveUI;
global using ReactiveUI.Primitives;
global using ReactiveUI.Primitives.Concurrency;
global using ReactiveUI.Primitives.Disposables;
global using ReactiveUI.Primitives.Extensions;
global using ReactiveUI.Primitives.Signals;
global using ReactiveUI.SourceGenerators;
global using ServiceLib.Aether; // PattN: the fork's Aether code
global using ServiceLib.Base;
global using ServiceLib.Common;
global using ServiceLib.Enums;
global using ServiceLib.Events;
global using ServiceLib.Handler;
global using ServiceLib.Handler.Builder;
global using ServiceLib.Handler.Fmt;
global using ServiceLib.Handler.SysProxy;
global using ServiceLib.Handler.Data;
global using ServiceLib.Helper;
global using ServiceLib.Manager;
global using ServiceLib.Models.Configs;
global using ServiceLib.Models.CoreConfigs;
global using ServiceLib.Models.Dto;
global using ServiceLib.Models.Entities;
global using ServiceLib.Resx;
global using ServiceLib.Services;
global using ServiceLib.Services.CoreConfig;
global using ServiceLib.Services.GitHub;
global using ServiceLib.Services.PerApp; // SaeidN: Per-App picker catalog
global using ServiceLib.Services.Diagnostics; // SaeidN S7: diagnostics
global using ServiceLib.Services.Smart; // SaeidN S8: smart select + Iran preset
global using ServiceLib.Services.Resilient; // SaeidN S9: resilient sub update + large-list pack
global using ServiceLib.Services.CoreRouting; // SaeidN S10: auto protocol -> core routing
global using ServiceLib.Services.DirectExceptions;
global using ServiceLib.Services.SubCategories;
global using ServiceLib.Services.Favorites; // SaeidN S28: Favorites // SaeidN S25: subscription categories // SaeidN S21: «استثناهای مستقیم»
global using ServiceLib.Services.Statistics;
global using ServiceLib.Services.SpeedTest; // SaeidN S32: download+upload speed test
global using ServiceLib.Services.SelfUpdate; // SaeidN S33: in-app self-update
global using SaeidN.SelfUpdate; // SaeidN S33: shared with AmazTool
global using SQLite;
