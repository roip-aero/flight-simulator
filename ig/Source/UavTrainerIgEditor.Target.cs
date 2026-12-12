using UnrealBuildTool;

public class UavTrainerIgEditorTarget : TargetRules
{
	public UavTrainerIgEditorTarget(TargetInfo Target) : base(Target)
	{
		Type = TargetType.Editor;
		DefaultBuildSettings = BuildSettingsVersion.Latest;
		IncludeOrderVersion = EngineIncludeOrderVersion.Latest;
		ExtraModuleNames.Add("UavTrainerIg");
	}
}
