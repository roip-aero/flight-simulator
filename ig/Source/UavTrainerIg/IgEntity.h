#pragma once

#include "Cigi/CigiDecoder.h"
#include "CoreMinimal.h"
#include "GameFramework/Actor.h"
#include "IgEntity.generated.h"

class UStaticMeshComponent;

/** A UAV, vehicle or person placed by the host. Drawn as a box of about the right size until there are models (T5). */
UCLASS()
class AIgEntity : public AActor
{
	GENERATED_BODY()

public:
	AIgEntity();

	void SetType(Cigi::EntityType Type);

private:
	UPROPERTY()
	TObjectPtr<UStaticMeshComponent> Body;
};
