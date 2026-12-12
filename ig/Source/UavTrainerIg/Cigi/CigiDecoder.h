// Reads the host's CIGI 3.3 subset (docs/cigi.md). Plain C++ with no Unreal types, so ig/tests can build and run it
// without the engine.
#pragma once

#include <cstddef>
#include <cstdint>
#include <optional>
#include <vector>

namespace Cigi
{
	enum class EntityType : uint16_t { Uav = 1, Truck = 10, Car = 11, Person = 12 };

	/** Geodetic degrees, metres above mean sea level, attitude in degrees (compass heading, nose up, right wing down). */
	struct Entity
	{
		uint16_t Id = 0;
		EntityType Type = EntityType::Uav;
		double LatitudeDeg = 0, LongitudeDeg = 0, AltitudeMslM = 0;
		float HeadingDeg = 0, PitchDeg = 0, RollDeg = 0;
	};

	/** The payload camera, relative to the body of the entity it sits on. Offsets are metres forward, right and down. */
	struct View
	{
		uint16_t EntityId = 0;
		float ForwardM = 0, RightM = 0, DownM = 0;
		float RollDeg = 0, PitchDeg = 0, YawDeg = 0;
	};

	/** The payload camera's field of view, degrees. */
	struct FieldOfView
	{
		float HorizontalDeg = 0;
	};

	/** UTC. */
	struct Celestial
	{
		int Year = 0, Month = 0, Day = 0, Hour = 0, Minute = 0;
	};

	struct Atmosphere
	{
		float VisibilityM = 0, WindSpeedMps = 0, WindFromDeg = 0;
	};

	struct WeatherLayer
	{
		bool bEnabled = false;
		float CoveragePct = 0, BaseM = 0, ThicknessM = 0, VisibilityM = 0;
	};

	enum class Sensor : uint8_t { Daylight = 0, IrWhiteHot = 1, IrBlackHot = 2 };

	/**
	 * One datagram. The host repeats the whole class in every one, so a message replaces the one before it: an entity
	 * that is not listed is gone. That way a lost "remove" message leaves nothing behind.
	 */
	struct Message
	{
		uint32_t Frame = 0;
		std::vector<Entity> Entities;
		std::optional<View> Payload;
		std::optional<FieldOfView> Fov;
		std::optional<Celestial> Time;
		std::optional<Atmosphere> Air;
		WeatherLayer Cloud, Rain;
		bool bCameraFailed = false, bPaused = false;
		Sensor PayloadSensor = Sensor::Daylight;
	};

	/**
	 * Decodes one datagram. Returns nullptr on success, else why it was rejected; Out is then unspecified.
	 * Packets with an unknown id are skipped.
	 */
	const char* Decode(const uint8_t* Data, size_t Size, Message& Out);

	/** Drops datagrams that UDP repeated or delivered late. */
	class FrameGate
	{
	public:
		/** True if this frame is newer than the last accepted one, or the host started counting again. */
		bool Accept(uint32_t Frame);

	private:
		std::optional<uint32_t> Last;
	};
}
