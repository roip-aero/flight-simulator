#include "CigiDecoder.h"

#include <cmath>
#include <cstring>

namespace Cigi
{
	namespace
	{
		constexpr uint8_t IgControlId = 1, EntityControlId = 2, CelestialControlId = 9, AtmosphereControlId = 10,
		                  WeatherControlId = 12, ViewControlId = 16, ViewDefinitionId = 21, PayloadStateId = 201;
		constexpr uint8_t CloudLayer = 1, RainLayer = 4;
		constexpr uint8_t EntityActive = 1;
		constexpr uint16_t ByteSwapMagic = 0x8000;

		/** The host counts 20 frames a second and starts again at 1 with every class. */
		constexpr uint32_t LateFrames = 20;

		// The wire is little-endian, and so is every machine Unreal runs on.
		template <typename T>
		T Read(const uint8_t* Packet, size_t At)
		{
			T Value;
			std::memcpy(&Value, Packet + At, sizeof(T));
			return Value;
		}

		size_t ExpectedSize(uint8_t Id)
		{
			switch (Id)
			{
			case IgControlId: return 24;
			case EntityControlId: return 48;
			case CelestialControlId: return 16;
			case AtmosphereControlId: return 32;
			case WeatherControlId: return 56;
			case ViewControlId: return 32;
			case ViewDefinitionId: return 32;
			case PayloadStateId: return 8;
			default: return 0; // unknown: any size
			}
		}

		bool ReadEntity(const uint8_t* P, Message& Out)
		{
			if (P[4] != EntityActive) return true; // standby or removed: not part of the scene

			Entity E;
			E.Id = Read<uint16_t>(P, 2);
			E.Type = static_cast<EntityType>(Read<uint16_t>(P, 8));
			E.RollDeg = Read<float>(P, 12);
			E.PitchDeg = Read<float>(P, 16);
			E.HeadingDeg = Read<float>(P, 20);
			E.LatitudeDeg = Read<double>(P, 24);
			E.LongitudeDeg = Read<double>(P, 32);
			E.AltitudeMslM = Read<double>(P, 40);
			// Unreal cannot recover an actor that was given a NaN transform.
			if (!std::isfinite(E.RollDeg + E.PitchDeg + E.HeadingDeg) ||
			    !std::isfinite(E.LatitudeDeg + E.LongitudeDeg + E.AltitudeMslM))
				return false;
			Out.Entities.push_back(E);
			return true;
		}

		bool ReadView(const uint8_t* P, Message& Out)
		{
			if (Read<uint16_t>(P, 2) != 0) return true; // view 0 is the payload camera, the only one this IG renders

			View V;
			V.EntityId = Read<uint16_t>(P, 6);
			V.ForwardM = Read<float>(P, 8);
			V.RightM = Read<float>(P, 12);
			V.DownM = Read<float>(P, 16);
			V.RollDeg = Read<float>(P, 20);
			V.PitchDeg = Read<float>(P, 24);
			V.YawDeg = Read<float>(P, 28);
			if (!std::isfinite(V.ForwardM + V.RightM + V.DownM + V.RollDeg + V.PitchDeg + V.YawDeg)) return false;
			Out.Payload = V;
			return true;
		}

		bool ReadViewDefinition(const uint8_t* P, Message& Out)
		{
			constexpr uint8_t LeftAndRight = 0b1100;
			if (Read<uint16_t>(P, 2) != 0 || (P[5] & LeftAndRight) != LeftAndRight) return true;

			// Width is all a camera needs: its height follows from the picture's shape.
			FieldOfView F;
			F.HorizontalDeg = Read<float>(P, 20) - Read<float>(P, 16);
			if (!(F.HorizontalDeg > 0 && F.HorizontalDeg < 180)) return false; // also catches NaN
			Out.Fov = F;
			return true;
		}

		void ReadCelestial(const uint8_t* P, Message& Out)
		{
			const uint32_t Date = Read<uint32_t>(P, 8); // MMDDYYYY
			Celestial C;
			C.Hour = P[2];
			C.Minute = P[3];
			C.Month = static_cast<int>(Date / 1000000);
			C.Day = static_cast<int>(Date / 10000 % 100);
			C.Year = static_cast<int>(Date % 10000);
			Out.Time = C;
		}

		void ReadAtmosphere(const uint8_t* P, Message& Out)
		{
			Atmosphere A;
			A.VisibilityM = Read<float>(P, 8);
			A.WindSpeedMps = Read<float>(P, 12);
			A.WindFromDeg = Read<float>(P, 20);
			Out.Air = A;
		}

		void ReadWeather(const uint8_t* P, Message& Out)
		{
			WeatherLayer L;
			L.bEnabled = (P[6] & 1) != 0;
			L.VisibilityM = Read<float>(P, 12);
			L.CoveragePct = Read<float>(P, 20);
			L.BaseM = Read<float>(P, 24);
			L.ThicknessM = Read<float>(P, 28);
			if (P[4] == CloudLayer) Out.Cloud = L;
			else if (P[4] == RainLayer) Out.Rain = L;
		}
	}

	const char* Decode(const uint8_t* Data, size_t Size, Message& Out)
	{
		Out = Message();
		if (Size < 24 || Data[0] != IgControlId) return "does not start with IG Control";

		for (size_t At = 0; At < Size;)
		{
			if (Size - At < 2) return "ends inside a packet header";
			const uint8_t* P = Data + At;
			const size_t PacketSize = P[1];
			if (PacketSize < 2 || PacketSize > Size - At) return "packet size runs past the datagram";
			const size_t Expected = ExpectedSize(P[0]);
			if (Expected != 0 && PacketSize != Expected) return "packet size does not match its id";

			switch (P[0])
			{
			case IgControlId:
				if (P[2] != 3) return "not CIGI 3";
				if (Read<uint16_t>(P, 6) != ByteSwapMagic) return "not little-endian";
				Out.Frame = Read<uint32_t>(P, 8);
				break;
			case EntityControlId:
				if (!ReadEntity(P, Out)) return "entity position or attitude is not a number";
				break;
			case ViewControlId:
				if (!ReadView(P, Out)) return "view offset or angle is not a number";
				break;
			case ViewDefinitionId:
				if (!ReadViewDefinition(P, Out)) return "field of view is not between 0 and 180 degrees";
				break;
			case CelestialControlId: ReadCelestial(P, Out); break;
			case AtmosphereControlId: ReadAtmosphere(P, Out); break;
			case WeatherControlId: ReadWeather(P, Out); break;
			case PayloadStateId:
				Out.bCameraFailed = (P[2] & 1) != 0;
				Out.bPaused = (P[2] & 2) != 0;
				if (P[3] > static_cast<uint8_t>(Sensor::IrBlackHot)) return "unknown payload sensor";
				Out.PayloadSensor = static_cast<Sensor>(P[3]);
				break;
			default: break;
			}
			At += PacketSize;
		}
		return nullptr;
	}

	bool FrameGate::Accept(uint32_t Frame)
	{
		// Unsigned subtraction keeps this right when the counter wraps.
		if (Last && *Last - Frame < LateFrames) return false;
		Last = Frame;
		return true;
	}
}
