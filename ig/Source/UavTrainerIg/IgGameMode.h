#pragma once

#include "Cigi/CigiReceiver.h"
#include "CoreMinimal.h"
#include "GameFramework/GameModeBase.h"
#include "IgWeather.h"
#include "VideoStreamer.h"
#include "IgGameMode.generated.h"

class ACameraActor;
class ACesiumGeoreference;
class ACesiumSunSky;
class AIgEntity;
class UExponentialHeightFogComponent;
class UMaterialInstanceDynamic;
class UVolumetricCloudComponent;

/**
 * The whole IG: builds the Marana scene from the host's tiles, then follows the host's CIGI messages.
 * Settings are in Config/DefaultGame.ini and can be overridden on the command line.
 */
UCLASS(Config = Game)
class AIgGameMode : public AGameModeBase
{
	GENERATED_BODY()

public:
	AIgGameMode();
	virtual void BeginPlay() override;
	virtual void EndPlay(const EEndPlayReason::Type Reason) override;
	virtual void Tick(float DeltaSeconds) override;

private:
	void BuildScene();
	void Apply(const Cigi::Message& Message);
	void UpdateEntities(const Cigi::Message& Message);
	void UpdateCamera(const Cigi::Message& Message);
	void UpdateSensor(Cigi::Sensor Sensor);
	void UpdateCameraFailure(bool bFailed);
	void UpdateWeather(const IgWeather::Scene& Weather);
	void UpdatePostProcess();
	void UpdateSun(const Cigi::Celestial& Time);
	void StartVideo();
	void CaptureFrame();

	UPROPERTY(Config)
	FString TilesUrl = TEXT("http://localhost:5080/tiles");
	UPROPERTY(Config)
	int32 CigiPort = 8004;
	/** Where QGC listens. Empty turns the video off. */
	UPROPERTY(Config)
	FString VideoUrl = TEXT("rtp://127.0.0.1:5600");
	UPROPERTY(Config)
	FString FfmpegPath = TEXT("ffmpeg");
	/** FFmpeg's encoder and its options */
	UPROPERTY(Config)
	FString VideoEncoder;
	UPROPERTY(Config)
	int32 ImageryMinZoom = 10;
	UPROPERTY(Config)
	int32 ImageryMaxZoom = 18;
	UPROPERTY(Config)
	double OriginLatitudeDeg = 32.4113;
	UPROPERTY(Config)
	double OriginLongitudeDeg = -111.2183;
	UPROPERTY(Config)
	double OriginAltitudeMslM = 616;

	UPROPERTY()
	TObjectPtr<ACesiumGeoreference> Georeference;
	UPROPERTY()
	TObjectPtr<ACesiumSunSky> Sky;
	UPROPERTY()
	TObjectPtr<ACameraActor> PayloadCamera;
	UPROPERTY()
	TObjectPtr<UMaterialInstanceDynamic> Infrared;
	UPROPERTY()
	TObjectPtr<UExponentialHeightFogComponent> Fog;
	UPROPERTY()
	TObjectPtr<UVolumetricCloudComponent> Clouds;
	UPROPERTY()
	TObjectPtr<UMaterialInstanceDynamic> CloudMaterial;
	UPROPERTY()
	TObjectPtr<UMaterialInstanceDynamic> Rain;
	UPROPERTY()
	TMap<int32, TObjectPtr<AIgEntity>> Entities;

	FCigiReceiver Receiver;
	int32 OwnEntityId = 0;
	Cigi::Sensor ShownSensor = Cigi::Sensor::Daylight;
	bool bShownFailed = false;
	IgWeather::Scene ShownWeather;

	TUniquePtr<FVideoStreamer> Video;
	TArray<FColor> Pixels;
	double NextCaptureAt = 0;
	FDelegateHandle DrawnHandle;
};
