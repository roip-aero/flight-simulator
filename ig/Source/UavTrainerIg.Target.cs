using UnrealBuildTool;

public class UavTrainerIgTarget : TargetRules
{
	public UavTrainerIgTarget(TargetInfo Target) : base(Target)
	{
		Type = TargetType.Game;
		DefaultBuildSettings = BuildSettingsVersion.Latest;
		IncludeOrderVersion = EngineIncludeOrderVersion.Latest;
		ExtraModuleNames.Add("UavTrainerIg");
	}
}
