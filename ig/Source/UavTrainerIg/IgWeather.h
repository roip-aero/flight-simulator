// What the host's CIGI weather means for the scene. Plain C++ with no Unreal types, so ig/tests can check it.
#pragma once

#include "Cigi/CigiDecoder.h"

#include <algorithm>
#include <cmath>

namespace IgWeather
{
	struct Scene
	{
		/** For the exponential height fog, with next to no height falloff. */
		float FogDensity = 0;
		bool bClouds = false;
		/** Coverage 0..1; the layer's bottom (above mean sea level) and height are in km, as Unreal wants them. */
		float CloudCoverage = 0, CloudBottomKm = 0, CloudHeightKm = 0;
		/** 0 is dry, 1 the heaviest rain. */
		float Rain = 0;

		bool operator==(const Scene&) const = default;
	};

	/** The host's default weather has this visibility. */
	constexpr float ClearVisibilityM = 20000;

	/**
	 * Fog that leaves 5% contrast at the visibility distance: extinction per metre is 3 / visibility. Unreal's fog lets
	 * 2^(-density / 1000 * centimetres) through, so density = 3 / (0.1 * ln 2) / visibility.
	 */
	inline float FogDensity(float VisibilityM)
	{
		if (!std::isfinite(VisibilityM)) VisibilityM = ClearVisibilityM;
		return 43.28f / std::max(VisibilityM, 50.f);
	}

	inline Scene From(const Cigi::Message& Message)
	{
		const auto Finite = [](float Value) { return std::isfinite(Value) ? Value : 0.f; };

		Scene Out;
		Out.FogDensity = FogDensity(Message.Air ? Message.Air->VisibilityM : ClearVisibilityM);
		const Cigi::WeatherLayer& Cloud = Message.Cloud;
		Out.CloudCoverage = Cloud.bEnabled ? std::clamp(Finite(Cloud.CoveragePct) / 100, 0.f, 1.f) : 0.f;
		if (Out.CloudCoverage > 0)
		{
			Out.bClouds = true;
			Out.CloudBottomKm = std::max(Finite(Cloud.BaseM), 0.f) / 1000;
			Out.CloudHeightKm = std::max(Finite(Cloud.ThicknessM), 100.f) / 1000;
		}
		if (Message.Rain.bEnabled) Out.Rain = std::clamp(Finite(Message.Rain.CoveragePct) / 100, 0.f, 1.f);
		return Out;
	}
}
