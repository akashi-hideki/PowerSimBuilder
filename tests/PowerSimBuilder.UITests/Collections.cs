using Xunit;

namespace PowerSimBuilder.UITests;

// Python プロセス起動（Q1〜Q6）— 直列化
[CollectionDefinition("SubsystemExporterSerial", DisableParallelization = true)]
public class SubsystemExporterSerialCollection { }

// GUI 起動（E2E）— 直列化
[CollectionDefinition("GuiE2ESerial", DisableParallelization = true)]
public class GuiE2ESerialCollection { }