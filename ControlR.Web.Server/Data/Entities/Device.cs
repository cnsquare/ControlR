using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Runtime.InteropServices;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

public class Device : TenantEntityBase
{
  /// <summary>
  /// A per-device override for the name the agent applies to the operating system (Windows Services
  /// and Installed Apps). Null or empty means use the OS default. Windows only.
  /// </summary>
  [StringLength(60)]
  public string? AgentDisplayName { get; set; }

  [StringLength(50)]
  public string AgentVersion { get; set; } = string.Empty;

  [StringLength(100)]
  public string Alias { get; set; } = string.Empty;
  public string ConnectionId { get; set; } = string.Empty;
  public double CpuUtilization { get; set; }
  public string[] CurrentUsers { get; set; } = [];
  public Customer? Customer { get; set; }
  public Guid? CustomerId { get; set; }
  public Guid? DeviceGroupId { get; set; }
  public List<DeviceGroupMember>? DeviceGroupMembers { get; set; }

  [StringLength(255)]
  public string DnsHostName { get; set; } = string.Empty;
  public List<Drive> Drives { get; set; } = [];
  public bool Is64Bit { get; set; }
  public bool IsOnline { get; set; }
  public DateTimeOffset LastSeen { get; set; }

  [StringLength(15)]
  public string LocalIpV4 { get; set; } = string.Empty;

  [StringLength(39)]
  public string LocalIpV6 { get; set; } = string.Empty;
  public List<LogonToken>? LogonTokens { get; set; }
  public string[] MacAddresses { get; set; } = [];

  [StringLength(100)]
  public string Name { get; set; } = string.Empty;
  public Architecture OsArchitecture { get; set; }

  [StringLength(DtoLimits.DeviceNotesMaxLength)]
  public string Notes { get; set; } = string.Empty;

  [StringLength(300)]
  public string OsDescription { get; set; } = string.Empty;
  public SystemPlatform Platform { get; set; }
  public int ProcessorCount { get; set; }

  [StringLength(15)]
  public string PublicIpV4 { get; set; } = string.Empty;

  [StringLength(39)]
  public string PublicIpV6 { get; set; } = string.Empty;

  [StringLength(100)]
  public string PublicKey { get; set; } = string.Empty;
  public List<ScriptResult>? ScriptResults { get; set; }
  public List<Tag>? Tags { get; set; }
  public double TotalMemory { get; set; }
  public double TotalStorage { get; set; }
  public double UsedMemory { get; set; }

  [NotMapped]
  public double UsedMemoryPercent => UsedMemory / TotalMemory;
  public double UsedStorage { get; set; }

  [NotMapped]
  public double UsedStoragePercent => UsedStorage / TotalStorage;
}