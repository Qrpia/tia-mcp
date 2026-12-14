// Compile-only declarations mirroring the TIA Portal Openness API surface used by TiaMcp.
// No Siemens implementation code. Every member throws NotSupportedException.
//
// RULE: declare only what TiaMcp uses, and only what exists in the real Siemens.Engineering.dll (V20).
// After every change run scripts\audit-stub.ps1 on a PC with TIA Portal V20: it fails on any type or
// member that the real assembly does not have. Enum values are declared only where the code uses them.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Siemens.Engineering
{
    internal static class Stub { public static Exception Fail() => new NotSupportedException("Siemens.Engineering stub: build against the real TIA Portal V20 Openness DLLs."); }

    public interface IEngineeringObject
    {
        object GetAttribute(string name);
        void SetAttribute(string name, object value);
        IList<EngineeringAttributeInfo> GetAttributeInfos();
    }
    public enum EngineeringAttributeAccessMode { }
    public abstract class EngineeringAttributeInfo
    {
        public string Name => throw Stub.Fail();
        public EngineeringAttributeAccessMode AccessMode => throw Stub.Fail();
    }
    // Explicit implementations, as in the real assembly: code must cast to IEngineeringObject.
    public abstract class StubObject : IEngineeringObject
    {
        object IEngineeringObject.GetAttribute(string name) => throw Stub.Fail();
        void IEngineeringObject.SetAttribute(string name, object value) => throw Stub.Fail();
        IList<EngineeringAttributeInfo> IEngineeringObject.GetAttributeInfos() => throw Stub.Fail();
    }
    public interface IEngineeringService { }
    public interface IEngineeringServiceProvider { T GetService<T>() where T : IEngineeringService; }

    public abstract class StubList<T> : IEnumerable<T>
    {
        public IEnumerator<T> GetEnumerator() => throw Stub.Fail();
        IEnumerator IEnumerable.GetEnumerator() => throw Stub.Fail();
    }

    public class EngineeringException : Exception { }
    public class EngineeringTargetInvocationException : EngineeringException { }
    public class EngineeringObjectDisposedException : EngineeringException { }
    public class EngineeringSecurityException : EngineeringException { }

    [Flags] public enum ExportOptions { None = 0 }
    public enum ImportOptions { None = 0, Override = 1 }
    public enum TiaPortalMode { WithoutUserInterface = 0, WithUserInterface = 1 }
    public enum ProjectArchivationMode { Compressed = 1 }

    public class TiaPortal : StubObject, IDisposable
    {
        public TiaPortal(TiaPortalMode mode) => throw Stub.Fail();
        public ProjectComposition Projects => throw Stub.Fail();
        // V20 only (not in V17), verified by reflection on PublicAPI\V20 2026-12-14.
        public HW.HardwareCatalog.HardwareCatalog HardwareCatalog => throw Stub.Fail();
        public event EventHandler<EventArgs> Disposed { add => throw Stub.Fail(); remove => throw Stub.Fail(); }
        public static IList<TiaPortalProcess> GetProcesses() => throw Stub.Fail();
        public void Dispose() => throw Stub.Fail();
    }

    public abstract class TiaPortalProcess
    {
        public int Id => throw Stub.Fail();
        public TiaPortalMode Mode => throw Stub.Fail();
        public FileInfo ProjectPath => throw Stub.Fail();
        public TiaPortal Attach() => throw Stub.Fail();
    }

    public abstract class ProjectComposition : StubList<Project>
    {
        public Project Open(FileInfo path) => throw Stub.Fail();
    }

    // Verified by reflection on PublicAPI\V20 2026-12-14: ExportProjectTexts/ImportProjectTexts/LanguageSettings
    // are declared on ProjectBase.
    public abstract class ProjectBase : StubObject
    {
        public LanguageSettings LanguageSettings => throw Stub.Fail();
        public void ExportProjectTexts(FileInfo path, CultureInfo sourceLanguage, CultureInfo targetLanguage) => throw Stub.Fail();
        public ProjectTextResult ImportProjectTexts(FileInfo path, bool updateSourceLanguage) => throw Stub.Fail();
    }
    public abstract class ProjectTextResult : StubObject
    {
        public FileInfo Path => throw Stub.Fail();
        public ProjectTextResultState State => throw Stub.Fail();
    }
    public enum ProjectTextResultState { Info = 0, Warning = 1, Error = 2 }
    public abstract class LanguageSettings : StubObject
    {
        public LanguageAssociation ActiveLanguages => throw Stub.Fail();
        public Language ReferenceLanguage => throw Stub.Fail();
    }
    public abstract class LanguageAssociation : StubList<Language> { }

    public abstract class Project : ProjectBase
    {
        public string Name => throw Stub.Fail();
        public FileInfo Path => throw Stub.Fail();
        public bool IsModified => throw Stub.Fail();
        public HW.DeviceComposition Devices => throw Stub.Fail();
        public HW.DeviceUserGroupComposition DeviceGroups => throw Stub.Fail();
        public void Save() => throw Stub.Fail();
        public void Close() => throw Stub.Fail();
        public void Archive(DirectoryInfo targetDirectory, string targetName, ProjectArchivationMode archivationMode) => throw Stub.Fail();
    }

    public abstract class Language : StubObject { public CultureInfo Culture => throw Stub.Fail(); }
    public abstract class MultilingualText : StubObject { public MultilingualTextItemComposition Items => throw Stub.Fail(); }
    public abstract class MultilingualTextItem : StubObject
    {
        public Language Language => throw Stub.Fail();
        public string Text => throw Stub.Fail();
    }
    public abstract class MultilingualTextItemComposition : StubList<MultilingualTextItem> { }
}

namespace Siemens.Engineering.HW
{
    public abstract class HardwareObject : StubObject
    {
        public string Name => throw Stub.Fail();
        public DeviceItemComposition DeviceItems => throw Stub.Fail();
        public bool CanPlugNew(string typeIdentifier, string name, int positionNumber) => throw Stub.Fail();
        public DeviceItem PlugNew(string typeIdentifier, string name, int positionNumber) => throw Stub.Fail();
    }
    // Verified on V20 (2026-12-14): HardwareObject has no GetService; Device and DeviceItem have it.
    public abstract class Device : HardwareObject, IEngineeringServiceProvider
    {
        public T GetService<T>() where T : IEngineeringService => throw Stub.Fail();
        public void Delete() => throw Stub.Fail();
    }
    public abstract class DeviceItem : HardwareObject, IEngineeringServiceProvider
    {
        public T GetService<T>() where T : IEngineeringService => throw Stub.Fail();
        public AddressComposition Addresses => throw Stub.Fail();
        public void Delete() => throw Stub.Fail();
    }
    public abstract class Address : StubObject { }
    public abstract class AddressComposition : StubList<Address> { }
    public abstract class Node : StubObject { public string Name => throw Stub.Fail(); }
    public abstract class NodeComposition : StubList<Node> { }
    public abstract class DeviceComposition : StubList<Device>
    {
        public Device CreateWithItem(string typeIdentifier, string name, string deviceName) => throw Stub.Fail();
    }
    public abstract class DeviceItemComposition : StubList<DeviceItem> { }
    public abstract class DeviceGroup : StubObject
    {
        public string Name => throw Stub.Fail();
        public DeviceComposition Devices => throw Stub.Fail();
    }
    public abstract class DeviceUserGroup : DeviceGroup { public DeviceUserGroupComposition Groups => throw Stub.Fail(); }
    public abstract class DeviceUserGroupComposition : StubList<DeviceUserGroup> { }
    public abstract class Software : StubObject { public string Name => throw Stub.Fail(); }
}

namespace Siemens.Engineering.HW.Features
{
    public abstract class SoftwareContainer : StubObject, IEngineeringService { public HW.Software Software => throw Stub.Fail(); }
    public abstract class NetworkInterface : StubObject, IEngineeringService { public HW.NodeComposition Nodes => throw Stub.Fail(); }
}

namespace Siemens.Engineering.HW.HardwareCatalog
{
    // V20 only, verified by reflection on PublicAPI\V20 2026-12-14.
    public abstract class HardwareCatalog : StubObject { public IList<CatalogEntry> Find(string filter) => throw Stub.Fail(); }
    public abstract class CatalogEntry : StubObject
    {
        public string ArticleNumber => throw Stub.Fail();
        public string CatalogPath => throw Stub.Fail();
        public string Description => throw Stub.Fail();
        public string TypeIdentifier => throw Stub.Fail();
        public string Version => throw Stub.Fail();
    }
}

namespace Siemens.Engineering.SW
{
    public abstract class PlcSoftware : HW.Software, IEngineeringServiceProvider
    {
        public new string Name => throw Stub.Fail();
        public Blocks.PlcBlockSystemGroup BlockGroup => throw Stub.Fail();
        public ExternalSources.PlcExternalSourceSystemGroup ExternalSourceGroup => throw Stub.Fail();
        public Tags.PlcTagTableSystemGroup TagTableGroup => throw Stub.Fail();
        public T GetService<T>() where T : IEngineeringService => throw Stub.Fail();
    }
}

namespace Siemens.Engineering.SW.Blocks
{
    public enum ProgrammingLanguage { }

    public abstract class PlcBlock : StubObject, ExternalSources.IGenerateSource, IEngineeringServiceProvider
    {
        // Block-level compile (GetService<ICompilable>) - to be confirmed by audit-stub.ps1 on V20.
        public T GetService<T>() where T : IEngineeringService => throw Stub.Fail();
        public string Name => throw Stub.Fail();
        public int Number => throw Stub.Fail();
        public ProgrammingLanguage ProgrammingLanguage => throw Stub.Fail();
        public void Export(FileInfo path, ExportOptions exportOptions) => throw Stub.Fail();
    }
    public abstract class CodeBlock : PlcBlock { }
    public abstract class DataBlock : PlcBlock { }
    public abstract class OB : CodeBlock { }
    public abstract class FB : CodeBlock { }
    public abstract class FC : CodeBlock { }
    public abstract class GlobalDB : DataBlock { }
    public abstract class InstanceDB : DataBlock { }
    public abstract class ArrayDB : DataBlock { }
    public abstract class PlcBlockComposition : StubList<PlcBlock>
    {
        public IList<PlcBlock> Import(FileInfo path, ImportOptions importOptions) => throw Stub.Fail();
    }
    public abstract class PlcBlockGroup : StubObject
    {
        public string Name => throw Stub.Fail();
        public PlcBlockComposition Blocks => throw Stub.Fail();
        public PlcBlockUserGroupComposition Groups => throw Stub.Fail();
    }
    public abstract class PlcBlockSystemGroup : PlcBlockGroup { }
    public abstract class PlcBlockUserGroup : PlcBlockGroup { }
    public abstract class PlcBlockUserGroupComposition : StubList<PlcBlockUserGroup> { }
}

namespace Siemens.Engineering.SW.ExternalSources
{
    public enum GenerateBlockOption { None = 0 }
    public enum GenerateOptions { None = 0, WithDependencies = 1 }
    public interface IGenerateSource { }

    public abstract class PlcExternalSource : StubObject
    {
        public string Name => throw Stub.Fail();
        public IList<IEngineeringObject> GenerateBlocksFromSource(GenerateBlockOption option) => throw Stub.Fail();
        public void Delete() => throw Stub.Fail();
    }
    public abstract class PlcExternalSourceComposition : StubList<PlcExternalSource>
    {
        public PlcExternalSource CreateFromFile(string name, string path) => throw Stub.Fail();
    }
    public abstract class PlcExternalSourceGroup : StubObject { public PlcExternalSourceComposition ExternalSources => throw Stub.Fail(); }
    public abstract class PlcExternalSourceSystemGroup : PlcExternalSourceGroup
    {
        public void GenerateSource(IEnumerable<IGenerateSource> blocks, FileInfo sourceFile, GenerateOptions options) => throw Stub.Fail();
    }
}

namespace Siemens.Engineering.SW.Tags
{
    public abstract class PlcTag : StubObject
    {
        public string Name => throw Stub.Fail();
        public string DataTypeName => throw Stub.Fail();
        public string LogicalAddress => throw Stub.Fail();
        public MultilingualText Comment => throw Stub.Fail();
    }
    public abstract class PlcUserConstant : StubObject
    {
        public string Name => throw Stub.Fail();
        public string DataTypeName => throw Stub.Fail();
        public string Value => throw Stub.Fail();
        public MultilingualText Comment => throw Stub.Fail();
    }
    public abstract class PlcTagComposition : StubList<PlcTag> { }
    public abstract class PlcUserConstantComposition : StubList<PlcUserConstant> { }
    public abstract class PlcTagTable : StubObject
    {
        public string Name => throw Stub.Fail();
        public bool IsDefault => throw Stub.Fail();
        public PlcTagComposition Tags => throw Stub.Fail();
        public PlcUserConstantComposition UserConstants => throw Stub.Fail();
    }
    public abstract class PlcTagTableComposition : StubList<PlcTagTable> { }
    public abstract class PlcTagTableGroup : StubObject
    {
        public string Name => throw Stub.Fail();
        public PlcTagTableComposition TagTables => throw Stub.Fail();
        public PlcTagTableUserGroupComposition Groups => throw Stub.Fail();
    }
    public abstract class PlcTagTableSystemGroup : PlcTagTableGroup { }
    public abstract class PlcTagTableUserGroup : PlcTagTableGroup { }
    public abstract class PlcTagTableUserGroupComposition : StubList<PlcTagTableUserGroup> { }
}

namespace Siemens.Engineering.SW.Alarm
{
    // Verified by reflection on PublicAPI\V20 2026-12-14; obtained with PlcSoftware.GetService<PlcAlarmTextProvider>()
    // (tested live). Covers alarm texts and the alarm class of INSTANCES only, no priority.
    [Flags] public enum PlcAlarmTextXlsxExportOption { None = 0, IncludeInfoText = 1, IncludeAdditionalTexts = 2, IncludeAlarmClass = 4 }
    public enum PlcAlarmTextXlsxResultState { OK = 0, Warning = 1, Error = 2 }
    public abstract class PlcAlarmTextXlsxResult : StubObject
    {
        public FileInfo LogFilePath => throw Stub.Fail();
        public PlcAlarmTextXlsxResultState State => throw Stub.Fail();
    }
    public abstract class PlcAlarmTextProvider : StubObject, IEngineeringService
    {
        public PlcAlarmTextXlsxResult ExportInstanceTextsToXlsx(FileInfo path, IEnumerable<Language> languages, PlcAlarmTextXlsxExportOption options) => throw Stub.Fail();
        public PlcAlarmTextXlsxResult ImportInstanceTextsFromXlsx(FileInfo path, IEnumerable<Language> languages) => throw Stub.Fail();
    }
}

namespace Siemens.Engineering.Compiler
{
    public enum CompilerResultState { Success = 0, Warning = 2, Error = 3 }
    public interface ICompilable : IEngineeringService { CompilerResult Compile(); }
    public abstract class CompilerResult : StubObject
    {
        public CompilerResultState State => throw Stub.Fail();
        public int ErrorCount => throw Stub.Fail();
        public int WarningCount => throw Stub.Fail();
        public CompilerResultMessageComposition Messages => throw Stub.Fail();
    }
    public abstract class CompilerResultMessage : StubObject
    {
        public string Description => throw Stub.Fail();
        public CompilerResultState State => throw Stub.Fail();
        public CompilerResultMessageComposition Messages => throw Stub.Fail();
    }
    public abstract class CompilerResultMessageComposition : StubList<CompilerResultMessage> { }
}
