import { useEffect, useRef, useState } from 'react'
import {
  Cartesian3,
  CesiumTerrainProvider,
  EllipsoidTerrainProvider,
  ImageryLayer,
  Ion,
  Rectangle,
  TileMapServiceImageryProvider,
  UrlTemplateImageryProvider,
  buildModuleUrl,
  Viewer,
} from 'cesium'
import 'cesium/Build/Cesium/Widgets/widgets.css'
import './App.css'

// Air-gapped: never talk to Cesium ion.
Ion.defaultAccessToken = ''

// Marana Regional Airport (KAVQ)
const HOME = Cartesian3.fromDegrees(-111.2183, 32.4113, 6000)

type ImageryExtent = { minZoom: number; maxZoom: number; west: number; south: number; east: number; north: number }
type Health = { status: string; terrain: boolean; imagery: ImageryExtent | null }

// Base: Cesium's bundled low-res Natural Earth imagery (ships with Cesium, works offline).
// The local Marana imagery only covers a small area at high zoom, so it goes on top.
async function loadBaseImagery() {
  return new ImageryLayer(
    await TileMapServiceImageryProvider.fromUrl(buildModuleUrl('Assets/Textures/NaturalEarthII')),
  )
}

function localImagery(extent: ImageryExtent) {
  return new ImageryLayer(
    new UrlTemplateImageryProvider({
      url: '/tiles/imagery/{z}/{x}/{y}.png',
      minimumLevel: extent.minZoom,
      maximumLevel: extent.maxZoom,
      rectangle: Rectangle.fromDegrees(extent.west, extent.south, extent.east, extent.north),
    }),
  )
}

async function loadTerrain(hasTerrain: boolean) {
  if (!hasTerrain) return new EllipsoidTerrainProvider()
  return CesiumTerrainProvider.fromUrl('/tiles/terrain')
}

export default function App() {
  const container = useRef<HTMLDivElement>(null)
  const [health, setHealth] = useState<Health | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    if (!container.current) return
    let viewer: Viewer | undefined
    let cancelled = false

    ;(async () => {
      try {
        const h: Health = await fetch('/api/health').then((r) => r.json())
        setHealth(h)
        const [baseLayer, terrainProvider] = await Promise.all([loadBaseImagery(), loadTerrain(h.terrain)])
        if (cancelled || !container.current) return
        viewer = new Viewer(container.current, {
          baseLayer,
          terrainProvider,
          baseLayerPicker: false,
          geocoder: false,
          homeButton: false,
          sceneModePicker: false,
          navigationHelpButton: false,
          animation: false,
          timeline: false,
          fullscreenButton: false,
        })
        if (h.imagery) viewer.imageryLayers.add(localImagery(h.imagery))
        viewer.camera.setView({ destination: HOME })
        if (import.meta.env.DEV || new URLSearchParams(location.search).has('debug')) {
          ;(window as unknown as { viewer: Viewer }).viewer = viewer
        }
      } catch (e) {
        setError(String(e))
      }
    })()

    return () => {
      cancelled = true
      viewer?.destroy()
    }
  }, [])

  return (
    <div className="app">
      <div ref={container} className="globe" />
      <div className="status">
        {error
          ? `Error: ${error}`
          : health
            ? `Host ${health.status} · terrain ${health.terrain ? 'local' : 'none'} · imagery ${health.imagery ? 'local' : 'none'}`
            : 'Connecting to host…'}
      </div>
    </div>
  )
}
