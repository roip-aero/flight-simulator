import { useEffect, useRef, useState } from 'react'
import {
  Cartesian2,
  Cartesian3,
  Cartographic,
  CesiumTerrainProvider,
  Color,
  EllipsoidTerrainProvider,
  HeightReference,
  ImageryLayer,
  Ion,
  LabelStyle,
  Math as CesiumMath,
  Rectangle,
  ScreenSpaceEventHandler,
  ScreenSpaceEventType,
  TileMapServiceImageryProvider,
  UrlTemplateImageryProvider,
  VerticalOrigin,
  buildModuleUrl,
  Viewer,
} from 'cesium'
import 'cesium/Build/Cesium/Widgets/widgets.css'
import type { CgfEntity, Home } from './lesson.ts'

// Air-gapped: never talk to Cesium ion.
Ion.defaultAccessToken = ''

type ImageryExtent = { minZoom: number; maxZoom: number; west: number; south: number; east: number; north: number }
export type Health = { status: string; terrain: boolean; imagery: ImageryExtent | null }
/** A point clicked on the map; altitude is null when there is no local terrain to read it from. */
export type MapPoint = { lat: number; lon: number; altMslM: number | null }

// Base: Cesium's bundled low-res Natural Earth imagery (ships with Cesium, works offline).
// The local Marana imagery only covers a small area at high zoom, so it goes on top.
async function loadBaseImagery() {
  return new ImageryLayer(await TileMapServiceImageryProvider.fromUrl(buildModuleUrl('Assets/Textures/NaturalEarthII')))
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

type Props = {
  health: Health | null
  lessonKey: number
  home: Home | null
  entities: CgfEntity[]
  activeEntity: string | null
  /** While set, the pointer is a crosshair and clicks on the map are reported. */
  onPick: ((p: MapPoint) => void) | null
}

export default function Globe({ health, lessonKey, home, entities, activeEntity, onPick }: Props) {
  const container = useRef<HTMLDivElement>(null)
  const [viewer, setViewer] = useState<Viewer | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    if (!container.current || !health) return
    let created: Viewer | undefined
    let cancelled = false
    ;(async () => {
      try {
        const [baseLayer, terrainProvider] = await Promise.all([
          loadBaseImagery(),
          health.terrain ? CesiumTerrainProvider.fromUrl('/tiles/terrain') : new EllipsoidTerrainProvider(),
        ])
        if (cancelled || !container.current) return
        created = new Viewer(container.current, {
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
          infoBox: false,
          selectionIndicator: false,
        })
        // Double-click would otherwise lock the camera onto a marker.
        created.screenSpaceEventHandler.removeInputAction(ScreenSpaceEventType.LEFT_DOUBLE_CLICK)
        if (health.imagery) created.imageryLayers.add(localImagery(health.imagery))
        if (import.meta.env.DEV || new URLSearchParams(location.search).has('debug')) {
          ;(window as unknown as { viewer: Viewer }).viewer = created
        }
        setViewer(created)
      } catch (e) {
        setError(String(e))
      }
    })()
    return () => {
      cancelled = true
      setViewer(null)
      created?.destroy()
    }
  }, [health])

  // Move the camera when another lesson opens, not on every edit.
  const homeRef = useRef(home)
  useEffect(() => {
    homeRef.current = home
  })
  useEffect(() => {
    const h = homeRef.current
    viewer?.camera.setView({
      destination: Cartesian3.fromDegrees(h?.lon ?? -111.2183, h?.lat ?? 32.4113, 6000),
    })
  }, [viewer, lessonKey])

  useEffect(() => {
    if (!viewer || viewer.isDestroyed()) return
    viewer.entities.removeAll()
    if (home) addMarker(viewer, home.lat, home.lon, `Home · ${home.name}`, Color.WHITE, 12)
    for (const e of entities) {
      const color = e.id === activeEntity ? Color.YELLOW : Color.ORANGE
      e.path.forEach((p, i) => addMarker(viewer, p.lat, p.lon, i === 0 ? e.name : '', color, i === 0 ? 11 : 7))
      if (e.path.length > 1) {
        viewer.entities.add({
          polyline: {
            positions: e.path.map((p) => Cartesian3.fromDegrees(p.lon, p.lat)),
            width: 3,
            material: color,
            clampToGround: true,
          },
        })
      }
    }
  }, [viewer, home, entities, activeEntity])

  const picking = onPick !== null
  const pickRef = useRef(onPick)
  useEffect(() => {
    pickRef.current = onPick
  })
  useEffect(() => {
    if (!viewer || viewer.isDestroyed() || !picking) return
    const handler = new ScreenSpaceEventHandler(viewer.scene.canvas)
    handler.setInputAction((event: { position: Cartesian2 }) => {
      const ray = viewer.camera.getPickRay(event.position)
      const hit = ray && viewer.scene.globe.pick(ray, viewer.scene)
      if (!hit) return // clicked the sky
      const c = Cartographic.fromCartesian(hit)
      pickRef.current?.({
        lat: round(CesiumMath.toDegrees(c.latitude), 6),
        lon: round(CesiumMath.toDegrees(c.longitude), 6),
        altMslM: health?.terrain ? round(c.height, 1) : null,
      })
    }, ScreenSpaceEventType.LEFT_CLICK)
    return () => {
      handler.destroy()
    }
  }, [viewer, picking, health])

  return (
    <>
      <div ref={container} className={picking ? 'globe picking' : 'globe'} />
      {error && (
        <div className="map-error" role="alert">
          The map failed to load: {error}
        </div>
      )}
    </>
  )
}

const round = (v: number, digits: number) => Math.round(v * 10 ** digits) / 10 ** digits

function addMarker(viewer: Viewer, lat: number, lon: number, text: string, color: Color, size: number) {
  viewer.entities.add({
    position: Cartesian3.fromDegrees(lon, lat),
    point: {
      pixelSize: size,
      color,
      outlineColor: Color.BLACK,
      outlineWidth: 2,
      heightReference: HeightReference.CLAMP_TO_GROUND,
      disableDepthTestDistance: Number.POSITIVE_INFINITY,
    },
    label: text
      ? {
          text,
          font: '13px system-ui, sans-serif',
          style: LabelStyle.FILL_AND_OUTLINE,
          outlineWidth: 3,
          verticalOrigin: VerticalOrigin.BOTTOM,
          pixelOffset: new Cartesian2(0, -12),
          heightReference: HeightReference.CLAMP_TO_GROUND,
          disableDepthTestDistance: Number.POSITIVE_INFINITY,
        }
      : undefined,
  })
}
