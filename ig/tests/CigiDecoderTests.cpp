// Runs without Unreal: ig\tests\run.ps1. class-frame.bin is written by the host's encoder and checked by its tests
// (CigiMessageTests.The_ig_test_frame_is_current), so both ends are held to the same bytes.
#include "../Source/UavTrainerIg/Cigi/CigiDecoder.h"
#include "../Source/UavTrainerIg/IgWeather.h"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <iterator>
#include <limits>

static int Failures = 0;
#define CHECK(Condition) \
	do { if (!(Condition)) { ++Failures; std::printf("FAILED %s:%d  %s\n", __FILE__, __LINE__, #Condition); } } while (false)

using Bytes = std::vector<uint8_t>;

static const char* Decode(const Bytes& B, Cigi::Message& M) { return Cigi::Decode(B.data(), B.size(), M); }

static void DecodesTheHostsFrame(const Bytes& Frame)
{
	Cigi::Message M;
	CHECK(Decode(Frame, M) == nullptr);
	CHECK(M.Frame == 7);

	CHECK(M.Entities.size() == 2); // the third one in the file is a "remove"
	if (M.Entities.size() == 2)
	{
		const Cigi::Entity& Uav = M.Entities[0];
		CHECK(Uav.Id == 1 && Uav.Type == Cigi::EntityType::Uav);
		CHECK(Uav.LatitudeDeg == 32.4 && Uav.LongitudeDeg == -111.2 && Uav.AltitudeMslM == 919);
		CHECK(Uav.HeadingDeg == 90 && Uav.PitchDeg == 5 && Uav.RollDeg == -10);
		CHECK(M.Entities[1].Id == 101 && M.Entities[1].Type == Cigi::EntityType::Truck);
	}

	CHECK(M.Payload.has_value());
	if (M.Payload)
	{
		CHECK(M.Payload->EntityId == 1);
		CHECK(M.Payload->ForwardM == 0.5f && M.Payload->RightM == 0.25f && M.Payload->DownM == 0.125f);
		CHECK(M.Payload->RollDeg == 1 && M.Payload->PitchDeg == -30 && M.Payload->YawDeg == 45);
	}

	CHECK(M.Fov && M.Fov->HorizontalDeg == 20);

	CHECK(M.Time && M.Time->Year == 2026 && M.Time->Month == 10 && M.Time->Day == 15);
	CHECK(M.Time && M.Time->Hour == 17 && M.Time->Minute == 5);
	CHECK(M.Air && M.Air->VisibilityM == 2000 && M.Air->WindSpeedMps == 8 && M.Air->WindFromDeg == 270);
	CHECK(M.Cloud.bEnabled && M.Cloud.CoveragePct == 40 && M.Cloud.BaseM == 3000);
	CHECK(M.Cloud.ThicknessM == 500 && M.Cloud.VisibilityM == 20000);
	CHECK(!M.Rain.bEnabled && M.Rain.ThicknessM == 3000);
	CHECK(M.bCameraFailed && !M.bPaused);
	CHECK(M.PayloadSensor == Cigi::Sensor::IrBlackHot);
}

static void RejectsEveryTruncation(const Bytes& Frame)
{
	// Cut at a packet boundary is still a valid, shorter message; anywhere else is not.
	std::vector<bool> Boundary(Frame.size() + 1, false);
	for (size_t At = 0; At < Frame.size(); At += Frame[At + 1]) Boundary[At] = true;
	for (size_t Size = 0; Size < Frame.size(); ++Size)
	{
		const Bytes Cut(Frame.begin(), Frame.begin() + static_cast<std::ptrdiff_t>(Size)); // exact size, so overreads are visible to ASan
		Cigi::Message M;
		CHECK((Decode(Cut, M) == nullptr) == (Size > 0 && Boundary[Size]));
	}
}

static void RejectsWhatIsNotOurs(const Bytes& Frame)
{
	Cigi::Message M;
	auto Changed = [&](size_t At, uint8_t Value) { Bytes B = Frame; B[At] = Value; return B; };
	CHECK(Decode(Changed(0, 2), M) != nullptr);  // no IG Control first
	CHECK(Decode(Changed(2, 4), M) != nullptr);  // CIGI 4
	CHECK(Decode(Changed(7, 0), M) != nullptr);  // other byte order
	CHECK(Decode(Changed(25, 0), M) != nullptr); // zero-length packet would loop for ever

	for (size_t At = 0; At < Frame.size(); At += Frame[At + 1])
	{
		if (Frame[At] != 21) continue;
		Bytes NoWidth = Frame;
		std::memcpy(NoWidth.data() + At + 20, NoWidth.data() + At + 16, 4); // right edge = left edge
		CHECK(Decode(NoWidth, M) != nullptr);
	}

	CHECK(Decode(Changed(Frame.size() - 5, 3), M) != nullptr); // a sensor there is not (the file ends with payload state)

	Bytes NotANumber = Frame;
	const double Nan = std::numeric_limits<double>::quiet_NaN();
	std::memcpy(NotANumber.data() + 24 + 24, &Nan, sizeof Nan); // latitude of the first entity
	CHECK(Decode(NotANumber, M) != nullptr);
}

static void SkipsUnknownPackets(const Bytes& Frame)
{
	Bytes B = Frame;
	const Bytes Unknown = {250, 6, 1, 2, 3, 4};
	B.insert(B.begin() + 24, Unknown.begin(), Unknown.end());
	Cigi::Message M;
	CHECK(Decode(B, M) == nullptr);
	CHECK(M.Entities.size() == 2);
}

static void TurnsWeatherIntoAScene(const Bytes& Frame)
{
	const auto Near = [](float A, float B) { return std::fabs(A - B) < 1e-5f; };

	const IgWeather::Scene Clear = IgWeather::From(Cigi::Message());
	CHECK(Near(Clear.FogDensity, 43.28f / 20000) && !Clear.bClouds && Clear.Rain == 0);

	Cigi::Message M;
	CHECK(Decode(Frame, M) == nullptr);
	const IgWeather::Scene Lesson = IgWeather::From(M);
	CHECK(Near(Lesson.FogDensity, 43.28f / 2000)); // 2 km visibility
	CHECK(Lesson.bClouds && Near(Lesson.CloudCoverage, 0.4f));
	CHECK(Near(Lesson.CloudBottomKm, 3) && Near(Lesson.CloudHeightKm, 0.5f));
	CHECK(Lesson.Rain == 0); // the layer is there but switched off
	CHECK(Lesson == IgWeather::From(M) && !(Lesson == Clear));

	M.Rain.bEnabled = true;
	M.Rain.CoveragePct = 100;
	CHECK(IgWeather::From(M).Rain == 1);

	M.Cloud.CoveragePct = 0;
	CHECK(!IgWeather::From(M).bClouds);

	const float Nan = std::numeric_limits<float>::quiet_NaN();
	M.Air->VisibilityM = Nan;
	M.Cloud.CoveragePct = Nan;
	M.Rain.CoveragePct = Nan;
	const IgWeather::Scene Broken = IgWeather::From(M);
	CHECK(Broken.FogDensity == Clear.FogDensity && !Broken.bClouds && Broken.Rain == 0);
	CHECK(Near(IgWeather::FogDensity(0), 43.28f / 50)); // as thick as it gets
}

static void GateDropsLateAndRepeatedFrames()
{
	Cigi::FrameGate Gate;
	CHECK(Gate.Accept(100));
	CHECK(!Gate.Accept(100));
	CHECK(!Gate.Accept(99));
	CHECK(Gate.Accept(103)); // a gap is fine
	CHECK(Gate.Accept(1));   // the next class counts from 1 again
	CHECK(Gate.Accept(2));

	Cigi::FrameGate Wrapping;
	CHECK(Wrapping.Accept(0xFFFFFFFF));
	CHECK(Wrapping.Accept(0));
	CHECK(!Wrapping.Accept(0xFFFFFFFF));
}

int main(int Count, char** Arguments)
{
	if (Count != 2) { std::printf("usage: CigiDecoderTests <class-frame.bin>\n"); return 2; }
	std::ifstream File(Arguments[1], std::ios::binary);
	const Bytes Frame((std::istreambuf_iterator<char>(File)), std::istreambuf_iterator<char>());
	if (Frame.size() < 26) { std::printf("cannot read %s\n", Arguments[1]); return 2; }

	DecodesTheHostsFrame(Frame);
	RejectsEveryTruncation(Frame);
	RejectsWhatIsNotOurs(Frame);
	SkipsUnknownPackets(Frame);
	TurnsWeatherIntoAScene(Frame);
	GateDropsLateAndRepeatedFrames();

	std::printf(Failures == 0 ? "All CIGI decoder tests passed.\n" : "%d check(s) failed.\n", Failures);
	return Failures == 0 ? 0 : 1;
}
