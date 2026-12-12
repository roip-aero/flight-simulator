using UnrealBuildTool;

public class UavTrainerIg : ModuleRules
{
	public UavTrainerIg(ReadOnlyTargetRules Target) : base(Target)
	{
		PCHUsage = PCHUsageMode.UseExplicitOrSharedPCHs;
		PrivateIncludePaths.Add(ModuleDirectory);
		PublicDependencyModuleNames.AddRange(new[] { "Core", "CoreUObject", "Engine" });
		PrivateDependencyModuleNames.AddRange(new[] { "CesiumRuntime", "Networking", "Sockets" });
	}
}
