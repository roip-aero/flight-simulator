#include "IgGameMode.h"

#include "Camera/CameraActor.h"
#include "Camera/CameraComponent.h"
#include "Camera/PlayerCameraManager.h"
#include "Cesium3DTileset.h"
#include "CesiumGeoreference.h"
#include "CesiumSunSky.h"
#include "CesiumUrlTemplateRasterOverlay.h"
#include "Components/ExponentialHeightFogComponent.h"
#include "Components/VolumetricCloudComponent.h"
#include "Engine/ExponentialHeightFog.h"
#include "Engine/GameViewportClient.h"
#include "Engine/World.h"
#include "GameFramework/PlayerController.h"
#include "IgEntity.h"
#include "Materials/MaterialInstanceDynamic.h"
#include "Materials/MaterialInterface.h"
#include "Misc/CommandLine.h"
#include "Misc/Parse.h"
#include "UnrealClient.h"

DEFINE_LOG_CATEGORY_STATIC(LogIg, Log, All);

AIgGameMode::AIgGameMode()
{
	PrimaryActorTick.bCanEverTick = true;
	DefaultPawnClass = nullptr; // nobody walks around in here: the only view is the payload camera
	HUDClass = nullptr;
}

void AIgGameMode::BeginPlay()
{
	Super::BeginPlay();
	FParse::Value(FCommandLine::Get(), TEXT("TilesUrl="), TilesUrl);
	FParse::Value(FCommandLine::Get(), TEXT("CigiPort="), CigiPort);
	FParse::Value(FCommandLine::Get(), TEXT("VideoUrl="), VideoUrl);
	FParse::Value(FCommandLine::Get(), TEXT("VideoEncoder="), VideoEncoder);
	FParse::Value(FCommandLine::Get(), TEXT("FfmpegPath="), FfmpegPath);
	TilesUrl.RemoveFromEnd(TEXT("/"));

	BuildScene();
	Receiver.Open(CigiPort);
	StartVideo();
}

void AIgGameMode::EndPlay(const EEndPlayReason::Type Reason)
{
	if (UGameViewportClient* Viewport = GetWorld()->GetGameViewport()) Viewport->OnDrawn().Remove(DrawnHandle);
	Video.Reset();
	Super::EndPlay(Reason);
}

void AIgGameMode::BuildScene()
{
	UWorld* World = GetWorld();

	// The tiles carry heights above mean sea level as if they were ellipsoid heights, and so does CIGI, so the two
	// match without a geoid correction (docs/cigi.md).
	Georeference = ACesiumGeoreference::GetDefaultGeoreference(World);
	Georeference->SetOriginLongitudeLatitudeHeight(FVector(OriginLongitudeDeg, OriginLatitudeDeg, OriginAltitudeMslM));

	ACesium3DTileset* Terrain = World->SpawnActor<ACesium3DTileset>();
	Terrain->SetCreatePhysicsMeshes(false); // nothing collides here, SITL does the flying
	Terrain->SetTilesetSource(ETilesetSource::FromUrl);
	Terrain->SetUrl(TilesUrl + TEXT("/terrain/layer.json"));

	UCesiumUrlTemplateRasterOverlay* Imagery = NewObject<UCesiumUrlTemplateRasterOverlay>(Terrain);
	// Cesium counts {y} from the south; our tiles are XYZ, counted from the north.
	Imagery->TemplateUrl = TilesUrl + TEXT("/imagery/{z}/{x}/{reverseY}.png");
	Imagery->MinimumLevel = ImageryMinZoom;
	Imagery->MaximumLevel = ImageryMaxZoom;
	Terrain->AddInstanceComponent(Imagery);
	Imagery->RegisterComponent();

	Sky = World->SpawnActor<ACesiumSunSky>();
	Sky->TimeZone = 0; // CIGI time is UTC
	Sky->UseDaylightSavingTime = false;

	// Until the host sends a view: 300 m above the runway, looking north and down.
	PayloadCamera = World->SpawnActor<ACameraActor>(FVector(0, 0, 30000), FRotator(-30, -90, 0));
	PayloadCamera->GetCameraComponent()->bConstrainAspectRatio = false;

	// Made by Scripts/make_infrared_material.py
	UMaterialInterface* Material = LoadObject<UMaterialInterface>(nullptr, TEXT("/Game/Ig/M_Infrared.M_Infrared"));
	if (Material) Infrared = UMaterialInstanceDynamic::Create(Material, this);
	else UE_LOG(LogIg, Error, TEXT("No infrared material, so IR will look like daylight. Run Scripts/make_infrared_material.py (README)."));

	// The same fog at any height the UAV flies at.
	Fog = World->SpawnActor<AExponentialHeightFog>()->GetComponent();
	Fog->SetFogHeightFalloff(0.001f);

	Clouds = World->SpawnActor<AVolumetricCloud>()->FindComponentByClass<UVolumetricCloudComponent>();
	Clouds->SetVisibility(false);

	// Made by Scripts/make_weather_materials.py
	Material = LoadObject<UMaterialInterface>(nullptr, TEXT("/Game/Ig/M_Clouds.M_Clouds"));
	if (Material)
	{
		CloudMaterial = UMaterialInstanceDynamic::Create(Material, this);
		Clouds->SetMaterial(CloudMaterial);
	}
	else UE_LOG(LogIg, Error, TEXT("No cloud material, so there will be no clouds. Run Scripts/make_weather_materials.py (README)."));
	Material = LoadObject<UMaterialInterface>(nullptr, TEXT("/Game/Ig/M_Rain.M_Rain"));
	if (Material) Rain = UMaterialInstanceDynamic::Create(Material, this);
	else UE_LOG(LogIg, Error, TEXT("No rain material, so rain will not show. Run Scripts/make_weather_materials.py (README)."));

	UpdateWeather(IgWeather::From(Cigi::Message())); // clear until the host says otherwise
}

void AIgGameMode::Tick(float DeltaSeconds)
{
	Super::Tick(DeltaSeconds);

	APlayerController* Player = GetWorld()->GetFirstPlayerController();
	if (Player && PayloadCamera && Player->GetViewTarget() != PayloadCamera.Get()) Player->SetViewTarget(PayloadCamera);

	Cigi::Message Message;
	if (Receiver.ReceiveNewest(Message)) Apply(Message);
}

void AIgGameMode::Apply(const Cigi::Message& Message)
{
	UpdateEntities(Message);
	UpdateCamera(Message);
	UpdateSensor(Message.PayloadSensor);
	UpdateCameraFailure(Message.bCameraFailed);
	if (Message.Time) UpdateSun(*Message.Time);
	const IgWeather::Scene Weather = IgWeather::From(Message);
	if (!(Weather == ShownWeather)) UpdateWeather(Weather);
	// Pause needs nothing: the host keeps sending the same positions, and nothing here moves by itself.
}

void AIgGameMode::UpdateEntities(const Cigi::Message& Message)
{
	TSet<int32> Listed;
	for (const Cigi::Entity& E : Message.Entities)
	{
		Listed.Add(E.Id);
		TObjectPtr<AIgEntity>& Actor = Entities.FindOrAdd(E.Id);
		if (!Actor) Actor = GetWorld()->SpawnActor<AIgEntity>();
		Actor->SetType(E.Type); // an id can be another kind of entity in the next class

		const FVector Location = Georeference->TransformLongitudeLatitudeHeightPositionToUnreal(
			FVector(E.LongitudeDeg, E.LatitudeDeg, E.AltitudeMslM));
		// East-South-Up: yaw 0 is east, so north (heading 0) is yaw -90.
		const FRotator Rotation = Georeference->TransformEastSouthUpRotatorToUnreal(
			FRotator(E.PitchDeg, E.HeadingDeg - 90, E.RollDeg), Location);
		Actor->SetActorLocationAndRotation(Location, Rotation);
	}

	for (auto It = Entities.CreateIterator(); It; ++It)
	{
		if (Listed.Contains(It.Key())) continue;
		It.Value()->Destroy(); // the camera, if it was on this one, stays where it was
		It.RemoveCurrent();
	}
}

void AIgGameMode::UpdateCamera(const Cigi::Message& Message)
{
	if (Message.Fov) PayloadCamera->GetCameraComponent()->SetFieldOfView(Message.Fov->HorizontalDeg);

	if (!Message.Payload) return;
	const Cigi::View& View = *Message.Payload;
	const TObjectPtr<AIgEntity>* Carrier = Entities.Find(View.EntityId);
	if (!Carrier) return;

	if (OwnEntityId != View.EntityId)
	{
		if (const TObjectPtr<AIgEntity>* Previous = Entities.Find(OwnEntityId)) (*Previous)->SetActorHiddenInGame(false);
		OwnEntityId = View.EntityId;
	}
	(*Carrier)->SetActorHiddenInGame(true); // the payload does not see its own aircraft

	const FTransform OnBody(FRotator(View.PitchDeg, View.YawDeg, View.RollDeg),
	                        FVector(View.ForwardM, View.RightM, -View.DownM) * 100);
	PayloadCamera->SetActorTransform(OnBody * (*Carrier)->GetActorTransform());
}

void AIgGameMode::UpdateSensor(Cigi::Sensor Sensor)
{
	if (Sensor == ShownSensor) return;
	ShownSensor = Sensor;
	UpdatePostProcess();
}

/** A failed camera gives a black picture. The video itself keeps running, so QGC shows black and not "no video". */
void AIgGameMode::UpdateCameraFailure(bool bFailed)
{
	if (bFailed == bShownFailed) return;
	APlayerController* Player = GetWorld()->GetFirstPlayerController();
	if (!Player || !Player->PlayerCameraManager) return; // tried again on the next message

	bShownFailed = bFailed;
	if (bFailed) Player->PlayerCameraManager->SetManualCameraFade(1, FLinearColor::Black, false);
	else Player->PlayerCameraManager->StopCameraFade();
	UpdatePostProcess();
}

void AIgGameMode::UpdateWeather(const IgWeather::Scene& Weather)
{
	ShownWeather = Weather;
	Fog->SetFogDensity(Weather.FogDensity);

	Clouds->SetVisibility(Weather.bClouds && CloudMaterial);
	if (Weather.bClouds && CloudMaterial)
	{
		CloudMaterial->SetScalarParameterValue(TEXT("Coverage"), Weather.CloudCoverage);
		Clouds->SetLayerBottomAltitude(Weather.CloudBottomKm);
		Clouds->SetLayerHeight(Weather.CloudHeightKm);
	}
	UpdatePostProcess();
}

/** The camera's post-process materials: IR, then rain over it. */
void AIgGameMode::UpdatePostProcess()
{
	FPostProcessSettings& Picture = PayloadCamera->GetCameraComponent()->PostProcessSettings;
	Picture.WeightedBlendables.Array.Reset();
	if (bShownFailed) return; // these are drawn after the fade to black, so they would show on top of it
	if (Infrared && ShownSensor != Cigi::Sensor::Daylight)
	{
		Infrared->SetScalarParameterValue(TEXT("BlackHot"), ShownSensor == Cigi::Sensor::IrBlackHot ? 1.f : 0.f);
		Picture.AddBlendable(Infrared, 1);
	}
	if (Rain && ShownWeather.Rain > 0)
	{
		Rain->SetScalarParameterValue(TEXT("Amount"), ShownWeather.Rain);
		Picture.AddBlendable(Rain, 1);
	}
}

void AIgGameMode::UpdateSun(const Cigi::Celestial& Time)
{
	const double Hours = Time.Hour + Time.Minute / 60.0;
	if (Sky->SolarTime == Hours && Sky->Day == Time.Day && Sky->Month == Time.Month && Sky->Year == Time.Year) return;
	Sky->SolarTime = Hours;
	Sky->Day = Time.Day;
	Sky->Month = Time.Month;
	Sky->Year = Time.Year;
	Sky->UpdateSun();
}

void AIgGameMode::StartVideo()
{
	UGameViewportClient* Viewport = GetWorld()->GetGameViewport();
	if (VideoUrl.IsEmpty() || !Viewport) return;
	Video = MakeUnique<FVideoStreamer>(FfmpegPath, VideoEncoder, VideoUrl);
	DrawnHandle = Viewport->OnDrawn().AddUObject(this, &AIgGameMode::CaptureFrame);
}

/** Hands the finished picture, with IR, weather and camera failure in it, to the streamer 30 times a second. */
void AIgGameMode::CaptureFrame()
{
	const double Now = FPlatformTime::Seconds();
	if (Now < NextCaptureAt) return;
	NextCaptureAt = FMath::Max(NextCaptureAt + 1.0 / 30, Now);

	// ReadPixels waits for the GPU to finish the frame. That is simple and adds no delay to the video, but it costs frame
	// rate; if that hurts, read back through FRHIGPUTextureReadback, which is one or two frames later.
	FViewport* Screen = GetWorld()->GetGameViewport()->Viewport;
	if (Screen && Screen->ReadPixels(Pixels)) Video->Send(Pixels, Screen->GetSizeXY());
}
