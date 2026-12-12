#include "IgEntity.h"

#include "Components/StaticMeshComponent.h"
#include "Engine/StaticMesh.h"
#include "UObject/ConstructorHelpers.h"

AIgEntity::AIgEntity()
{
	RootComponent = CreateDefaultSubobject<USceneComponent>(TEXT("Root"));
	RootComponent->SetMobility(EComponentMobility::Movable);

	Body = CreateDefaultSubobject<UStaticMeshComponent>(TEXT("Body"));
	Body->SetupAttachment(RootComponent);
	Body->SetMobility(EComponentMobility::Movable);
	Body->SetCollisionEnabled(ECollisionEnabled::NoCollision);
	static ConstructorHelpers::FObjectFinder<UStaticMesh> Cube(TEXT("/Engine/BasicShapes/Cube.Cube"));
	Body->SetStaticMesh(Cube.Object);
	// Marks it as hot for the infrared material: engines and people are warmer than the desert.
	Body->SetRenderCustomDepth(true);
	Body->SetCustomDepthStencilValue(1);
}

void AIgEntity::SetType(Cigi::EntityType Type)
{
	FVector SizeM(4.5, 1.8, 1.5); // car: length, width, height
	if (Type == Cigi::EntityType::Uav) SizeM = FVector(2.5, 4.5, 0.5);
	else if (Type == Cigi::EntityType::Truck) SizeM = FVector(8, 2.5, 3);
	else if (Type == Cigi::EntityType::Person) SizeM = FVector(0.4, 0.6, 1.8);

	Body->SetRelativeScale3D(SizeM); // the engine's cube is 1 m
	// Ground entities are positioned by the point they stand on, a UAV by its centre.
	Body->SetRelativeLocation(FVector(0, 0, Type == Cigi::EntityType::Uav ? 0 : SizeM.Z * 50));
}
