import { useEffect, useRef, useState } from 'react'
import {
  Cartesian2,
  Cartesian3,
  Cartographic,
  CesiumTerrainProvider,
  Color,
  ConstantPositionProperty,
  ConstantProperty,
  Credit,
  Entity,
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
      // Shown on the map itself (second argument), not behind the "Data attribution" link.
      credit: new Credit('Imagery: USDA NAIP · Elevation: USGS 3DEP', true),
    }),
  )
}

/** A labelled dot. Without `altM` it sits on the ground. */
export type Marker = { id: string; lat: number; lon: number; altM?: number; text: string; color: MapColor; size: number; labelBelow?: boolean; stack?: number }
/** A path. Points without `altM` are drawn at the `groundM` height. */
export type Line = { id: string; points: { lat: number; lon: number; altM?: number }[]; color: MapColor }
export type MapColor = 'white' | 'orange' | 'yellow' | 'cyan' | 'magenta' | 'lime'

const COLORS: Record<MapColor, Color> = {
  white: Color.WHITE,
  orange: Color.ORANGE,
  yellow: Color.YELLOW,
  cyan: Color.CYAN,
  magenta: Color.MAGENTA,
  lime: Color.LIME,
}

type Props = {
  health: Health | null
  /** The camera moves to `center` when this changes, and not otherwise. */
  viewKey: string
  center: { lat: number; lon: number }
  markers: Marker[]
  lines: Line[]
  /** Ground height here, metres AMSL, for lines that follow the ground. */
  groundM: number
  /** While set, the pointer is a crosshair and clicks on the map are reported. */
  onPick?: ((p: MapPoint) => void) | null
}

export default function Globe({ health, viewKey, center, markers, lines, groundM, onPick = null }: Props) {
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

  const centerRef = useRef(center)
  useEffect(() => {
    centerRef.current = center
  })
  useEffect(() => {
    const c = centerRef.current
    viewer?.camera.setView({ destination: Cartesian3.fromDegrees(c.lon, c.lat, 6000) })
  }, [viewer, viewKey])

  // Entities are kept by id and updated in place: re-adding them several times a second makes them flicker.
  const drawn = useRef(new Map<string, { look: string; at: unknown; entity: Entity }>())
  useEffect(() => {
    const map = drawn.current
    return () => map.clear()
  }, [viewer])
  useEffect(() => {
    if (!viewer || viewer.isDestroyed()) return
    const unused = new Set(drawn.current.keys())
    // `at` says where the shape is. It is only rewritten when that changes: a ground line that is rewritten
    // several times a second never finishes drawing.
    const put = (id: string, look: string, at: unknown, create: () => Entity.ConstructorOptions, move: (e: Entity) => void) => {
      unused.delete(id)
      const old = drawn.current.get(id)
      if (old?.look === look) {
        if (old.at !== at) move(old.entity)
        old.at = at
        return
      }
      if (old) viewer.entities.remove(old.entity)
      drawn.current.set(id, { look, at, entity: viewer.entities.add(create()) })
    }
    for (const m of markers) {
      const position = () => Cartesian3.fromDegrees(m.lon, m.lat, m.altM ?? 0)
      put(
        `m:${m.id}`,
        `${m.text}|${m.color}|${m.size}|${m.altM === undefined}|${m.labelBelow}|${m.stack}`,
        `${m.lat},${m.lon},${m.altM}`,
        () => marker(position(), m),
        (e) => {
          e.position = new ConstantPositionProperty(position())
        },
      )
    }
    for (const l of lines) {
      if (l.points.length < 2) continue
      const positions = () => l.points.map((p) => Cartesian3.fromDegrees(p.lon, p.lat, p.altM ?? groundM))
      put(
        `l:${l.id}`,
        `${l.color}|${groundM}`,
        l.points,
        // Not draped on the terrain (Cesium's ground lines can stay undrawn while tiles stream in); instead the
        // line also shows where terrain is above it, which from overhead puts it in the same place.
        () => ({ polyline: { positions: positions(), width: 3, material: COLORS[l.color], depthFailMaterial: COLORS[l.color] } }),
        (e) => {
          e.polyline!.positions = new ConstantProperty(positions())
        },
      )
    }
    for (const id of unused) {
      viewer.entities.remove(drawn.current.get(id)!.entity)
      drawn.current.delete(id)
    }
  }, [viewer, markers, lines, groundM])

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

function marker(position: Cartesian3, m: Marker): Entity.ConstructorOptions {
  const heightReference = m.altM === undefined ? HeightReference.CLAMP_TO_GROUND : HeightReference.NONE
  return {
    position,
    point: {
      pixelSize: m.size,
      color: COLORS[m.color],
      outlineColor: Color.BLACK,
      outlineWidth: 2,
      heightReference,
      disableDepthTestDistance: Number.POSITIVE_INFINITY,
    },
    label: m.text
      ? {
          text: m.text,
          font: '600 13px system-ui, sans-serif',
          style: LabelStyle.FILL,
          // A backing plate reads over both pale ground and dark imagery.
          showBackground: true,
          backgroundColor: Color.BLACK.withAlpha(0.7),
          backgroundPadding: new Cartesian2(6, 3),
          verticalOrigin: m.labelBelow ? VerticalOrigin.TOP : VerticalOrigin.BOTTOM,
          // UAVs that share a spot (all of them, on the ground at home) get their names one above another.
          pixelOffset: new Cartesian2(0, m.labelBelow ? 12 : -12 - (m.stack ?? 0) * 22),
          heightReference,
          disableDepthTestDistance: Number.POSITIVE_INFINITY,
        }
      : undefined,
  }
}
