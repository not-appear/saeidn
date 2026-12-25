global using System.Collections.Concurrent;
global using System.Diagnostics;
global using System.Net;
global using System.Net.NetworkInformation;
global using System.Net.Sockets;
global using System.Reflection;
global using System.Runtime.InteropServices;
global using System.Security.Cryptography;
global using System.Text;
global using System.Text.Encodings.Web;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Text.Json.Serialization;
global using System.Text.RegularExpressions;
global using ReactiveUI;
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
global using ServiceLib.Models.CoreConfigs;
global using ServiceLib.Models.Configs;
global using ServiceLib.Models.Dto;
global using ServiceLib.Models.Entities;
global using ServiceLib.Resx;
global using ServiceLib.Services;
global using ServiceLib.Services.Diagnostics; // SaeidN S7: diagnostics
global using ServiceLib.Services.Smart; // SaeidN S8: smart select + Iran preset
global using ServiceLib.Services.Resilient; // SaeidN S9: resilient sub update + large-list pack
global using ServiceLib.Services.CoreRouting; // SaeidN S10: auto protocol -> core routing
global using ServiceLib.Services.DirectExceptions;
global using ServiceLib.Services.SubCategories;
global using ServiceLib.Services.Favorites; // SaeidN S28: Favorites // SaeidN S25: subscription categories // SaeidN S21
global using ServiceLib.ViewModels; // SaeidN S21
global using ServiceLib.Services.CoreConfig;
global using ServiceLib.Services.Statistics;
global using SQLite;
global using ServiceLib.Services.SpeedTest; // SaeidN S32
global using ServiceLib.Services.SelfUpdate; // SaeidN S33
global using SaeidN.SelfUpdate; // SaeidN S33
