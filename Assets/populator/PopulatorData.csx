//
// Populator data: presets made of layers, each layer with its own amount, placement rules and a
// weighted pool of things to spawn. Saved per player in FileSystem.Data.
//
// Scripts can't keep mutable statics, so all the local state lives in one PopulatorRuntime
// instance, reached through Populator.Local.
//

/// <summary>
/// How a layer decides how many things to place.
/// </summary>
public enum PopulateAmountMode
{
	/// <summary>Place exactly this many, if there is room.</summary>
	[Title( "Fixed count" )]
	Count,

	/// <summary>Place this many per 1000×1000 units of floor.</summary>
	[Title( "Density (per 1000² units)" )]
	Density,
}

/// <summary>
/// Which surfaces a layer may place things on.
/// </summary>
public enum PopulatePlacement
{
	/// <summary>NavMesh when the map has one, otherwise any floor.</summary>
	[Title( "Auto" )]
	Auto,

	/// <summary>Only walkable spots on the navmesh, good for pedestrians and NPCs.</summary>
	[Title( "NavMesh only" )]
	NavMesh,

	/// <summary>Every floor with headroom, including indoors and under bridges.</summary>
	[Title( "Any floor" )]
	AnyFloor,

	/// <summary>Only the highest surface, like the open ground and rooftops.</summary>
	[Title( "Top surface" )]
	TopSurface,
}

/// <summary>
/// The part of the map one layer fills.
/// </summary>
public enum PopulateLayerArea
{
	[Title( "Same as preset" )]
	Preset,

	[Title( "Whole map" )]
	WholeMap,

	[Title( "Around me" )]
	AroundMe,
}

/// <summary>
/// The part of the map a preset fills.
/// </summary>
public enum PopulateArea
{
	[Title( "Whole map" )]
	WholeMap,

	[Title( "Around me" )]
	AroundMe,
}

/// <summary>
/// One line in a layer's pool: a single spawnable, or a group of them (like every Carmageddon 2 power-up).
/// </summary>
public sealed class PopulatorPoolEntry
{
	/// <summary>
	/// A sandbox spawn ident (prop:, entity:, mount:, mountprefab:) or a populator group (group:...).
	/// </summary>
	public string Ident { get; set; }

	/// <summary>
	/// What the pool list shows.
	/// </summary>
	public string Title { get; set; }

	/// <summary>
	/// Relative chance of picking this entry. A group shares its weight between its members.
	/// </summary>
	public float Weight { get; set; } = 1f;
}

/// <summary>
/// A set of things placed with the same rules. Split things into layers when they need different
/// amounts or placement, like a few power-ups on open ground and many pedestrians on the navmesh.
/// </summary>
public sealed class PopulatorLayer
{
	[Property, Order( 0 ), Group( "Layer" )]
	public string Name { get; set; } = "Layer";

	[Property, Order( 1 ), Group( "Layer" )]
	public bool Enabled { get; set; } = true;

	[Property, Order( 2 ), Group( "Layer" ), Description( "Colour of this layer's pins in the preview." )]
	public Color Color { get; set; }

	[Property, Order( 3 ), Group( "Layer" ), Title( "Area" ),
		Description( "Where this layer goes. Lets a few things cover the whole map while costly ones, like NPCs, stay around you." )]
	public PopulateLayerArea Area { get; set; } = PopulateLayerArea.Preset;

	[Property, Order( 4 ), Group( "Layer" ), Range( 256f, 32768f ), Step( 64f ), Title( "Radius" ), Description( "How far around you to fill." )]
	public float Radius { get; set; } = 3000f;

	[Property, Order( 10 ), Group( "Amount" ), Title( "Mode" )]
	public PopulateAmountMode Mode { get; set; } = PopulateAmountMode.Count;

	[Property, Order( 11 ), Group( "Amount" ), Range( 0, 1000 ), Step( 1 ),
		Description( "Exactly how many to place, if there's room." )]
	public int Count { get; set; } = 25;

	[Property, Order( 12 ), Group( "Amount" ), Range( 0f, 10f ), Step( 0.05f ),
		Description( "How many per 1000×1000 units of floor." )]
	public float Density { get; set; } = 0.5f;

	[Property, Order( 13 ), Group( "Amount" ), Range( 0, 2000 ), Step( 1 ), Title( "Max count" ),
		Description( "Never place more than this, however big the map. 0 means no limit." )]
	public int MaxCount { get; set; } = 300;

	[Property, Order( 20 ), Group( "Placement" )]
	public PopulatePlacement Placement { get; set; } = PopulatePlacement.Auto;

	[Property, Order( 21 ), Group( "Placement" ), Range( 0f, 4096f ), Step( 16f ), Title( "Min spacing" ),
		Description( "No two things in this layer get closer than this." )]
	public float MinSpacing { get; set; } = 256f;

	[Property, Order( 22 ), Group( "Placement" ), Range( 0f, 89f ), Step( 1f ), Title( "Max slope" )]
	public float MaxSlope { get; set; } = 35f;

	[Property, Order( 23 ), Group( "Placement" ), Range( -64f, 512f ), Step( 1f ), Title( "Height offset" ),
		Description( "Lifts everything above the floor, like floating power-ups." )]
	public float HeightOffset { get; set; } = 0f;

	[Property, Order( 24 ), Group( "Placement" ), Title( "Random rotation" )]
	public bool RandomYaw { get; set; } = true;

	[Property, Order( 25 ), Group( "Placement" ), Title( "Avoid occupied spots" ),
		Description( "Skips spots where a prop, player or NPC already stands." )]
	public bool AvoidOccupied { get; set; } = true;

	[Property, Order( 26 ), Group( "Placement" ), Title( "Freeze props" ),
		Description( "Turns off physics motion on what spawns, so it stays exactly where it was placed." )]
	public bool Freeze { get; set; } = false;

	/// <summary>
	/// What this layer spawns, picked by weight.
	/// </summary>
	public List<PopulatorPoolEntry> Pool { get; set; } = new List<PopulatorPoolEntry>();
}

/// <summary>
/// A named population: an area and the layers that fill it.
/// </summary>
public sealed class PopulatorPreset
{
	[Property, Order( 0 ), Group( "Preset" )]
	public string Name { get; set; } = "New preset";

	[Property, Order( 1 ), Group( "Preset" )]
	public PopulateArea Area { get; set; } = PopulateArea.WholeMap;

	[Property, Order( 2 ), Group( "Preset" ), Range( 256f, 32768f ), Step( 64f ),
		Description( "How far around you to fill." )]
	public float Radius { get; set; } = 4096f;

	[Property, Order( 3 ), Group( "Preset" ), Description( "The same seed on the same map gives the same layout. Reroll picks a new one." )]
	public int Seed { get; set; } = 1;

	[Property, Order( 4 ), Group( "Preset" ), Range( 0f, 512f ), Step( 8f ), Title( "Layer separation" ),
		Description( "Things from different layers keep at least this far apart. Earlier layers get first pick." )]
	public float LayerSeparation { get; set; } = 64f;

	public List<PopulatorLayer> Layers { get; set; } = new List<PopulatorLayer>();
}

/// <summary>
/// Everything the player has saved.
/// </summary>
public sealed class PopulatorLibrary
{
	public List<PopulatorPreset> Presets { get; set; } = new List<PopulatorPreset>();
	public int Selected { get; set; }
	public bool ShowPreview { get; set; } = true;
	public bool ShowDensityGrid { get; set; } = false;
	public bool XRay { get; set; } = true;
	public float GridSize { get; set; } = 1024f;
}

/// <summary>
/// All of this player's populator state that outlives a menu page.
/// </summary>
public sealed class PopulatorRuntime
{
	public PopulatorLibrary Library { get; set; }
	public PopulatePlan Preview { get; set; }
	public PopulatorPlanJob Job { get; set; }
	public int PlanVersion { get; set; }
	public int SelectedLayer { get; set; }
	public List<PopulatorGridCell> Grid { get; set; }
	public int GridMax { get; set; }
	public PopulatorHostStatus Status { get; set; } = new PopulatorHostStatus();
	public int StatusVersion { get; set; }
	public List<PopulatorCatalogItem> EntityCache { get; set; }
	public bool EntityScanEverywhere { get; set; }
	public Dictionary<string, List<PopulatorCatalogItem>> GroupCache { get; set; } = new Dictionary<string, List<PopulatorCatalogItem>>();
}

/// <summary>
/// The one place the local state lives.
/// </summary>
public static class Populator
{
	public static readonly PopulatorRuntime Local = new PopulatorRuntime();
}

/// <summary>
/// Loads and saves the <see cref="PopulatorLibrary"/>, and makes the starter presets.
/// </summary>
public static class PopulatorStore
{
	const string Folder = "populator";
	const string FilePath = "populator/presets.json";

	public static PopulatorLibrary Library()
	{
		if ( Populator.Local.Library == null )
			Populator.Local.Library = Load();

		return Populator.Local.Library;
	}

	public static PopulatorPreset Current()
	{
		var lib = Library();
		if ( lib.Presets.Count == 0 ) lib.Presets.Add( CreateEmpty() );
		lib.Selected = Math.Clamp( lib.Selected, 0, lib.Presets.Count - 1 );
		return lib.Presets[lib.Selected];
	}

	public static PopulatorLayer CurrentLayer()
	{
		var preset = Current();
		if ( preset.Layers.Count == 0 ) return null;
		Populator.Local.SelectedLayer = Math.Clamp( Populator.Local.SelectedLayer, 0, preset.Layers.Count - 1 );
		return preset.Layers[Populator.Local.SelectedLayer];
	}

	static PopulatorLibrary Load()
	{
		PopulatorLibrary lib = null;

		try
		{
			if ( FileSystem.Data != null && FileSystem.Data.FileExists( FilePath ) )
				lib = Json.Deserialize<PopulatorLibrary>( FileSystem.Data.ReadAllText( FilePath ) );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Populator: couldn't read {FilePath}, starting fresh. {e.Message}" );
			lib = null;
		}

		if ( lib == null || lib.Presets == null || lib.Presets.Count == 0 )
			return CreateDefaultLibrary();

		foreach ( var preset in lib.Presets )
		{
			if ( preset.Layers == null ) preset.Layers = new List<PopulatorLayer>();
			foreach ( var layer in preset.Layers )
				if ( layer.Pool == null ) layer.Pool = new List<PopulatorPoolEntry>();
		}

		return lib;
	}

	public static void Save()
	{
		var lib = Populator.Local.Library;
		if ( lib == null || FileSystem.Data == null ) return;

		try
		{
			FileSystem.Data.CreateDirectory( Folder );
			FileSystem.Data.WriteAllText( FilePath, Json.Serialize( lib ) );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Populator: couldn't save presets. {e.Message}" );
		}
	}

	public static PopulatorLibrary CreateDefaultLibrary()
	{
		var lib = new PopulatorLibrary();
		lib.Presets.Add( CreateCarmageddon() );
		lib.Presets.Add( CreateEmpty() );
		return lib;
	}

	public static PopulatorPreset CreateEmpty()
	{
		var preset = new PopulatorPreset();
		preset.Name = "New preset";
		preset.Seed = Random.Shared.Next( 1, 99999 );
		preset.Layers.Add( CreateLayer( "Props", Color.Orange ) );
		return preset;
	}

	public static PopulatorLayer CreateLayer( string name, Color color )
	{
		var layer = new PopulatorLayer();
		layer.Name = name;
		layer.Color = color;
		return layer;
	}

	public static PopulatorPoolEntry CreateEntry( string ident, string title, float weight )
	{
		var entry = new PopulatorPoolEntry();
		entry.Ident = ident;
		entry.Title = title;
		entry.Weight = weight;
		return entry;
	}

	/// <summary>
	/// Power-ups floating over open ground, and pedestrians walking the navmesh.
	/// </summary>
	public static PopulatorPreset CreateCarmageddon()
	{
		var preset = new PopulatorPreset();
		preset.Name = "Carmageddon 2: power-ups & peds";
		preset.Seed = 2;
		preset.LayerSeparation = 96f;

		var powerups = CreateLayer( "Power-ups", new Color( 1f, 0.8f, 0.1f ) );
		powerups.Mode = PopulateAmountMode.Count;
		powerups.Count = 40;
		powerups.MinSpacing = 768f;
		powerups.MaxSlope = 25f;
		// The spawner already stands things on the floor, and these pickups have no gravity, so any
		// offset leaves them hanging in the air.
		powerups.HeightOffset = 0f;
		powerups.Placement = PopulatePlacement.AnyFloor;
		powerups.Pool.Add( CreateEntry( PopulatorCatalog.MountGroupIdent( "carma2", "powerup", "" ), "All Carmageddon 2 power-ups", 1f ) );
		preset.Layers.Add( powerups );

		// Carmageddon 2 peds run their full logic wherever they are (the mount only streams them on its own
		// tracks), so more than about 50 at once gets laggy. Keep them around the player.
		var peds = CreateLayer( "Pedestrians", new Color( 1f, 0.25f, 0.25f ) );
		peds.Mode = PopulateAmountMode.Count;
		peds.Count = 50;
		peds.Area = PopulateLayerArea.AroundMe;
		peds.Radius = 3000f;
		peds.MinSpacing = 160f;
		peds.Placement = PopulatePlacement.Auto;
		peds.Pool.Add( CreateEntry( PopulatorCatalog.MountGroupIdent( "carma2", "npc", "/peds/" ), "All Carmageddon 2 pedestrians", 1f ) );
		preset.Layers.Add( peds );

		return preset;
	}

	public static PopulatorPreset Clone( PopulatorPreset preset )
	{
		return Json.Deserialize<PopulatorPreset>( Json.Serialize( preset ) );
	}

	public static bool IsGroup( PopulatorPoolEntry entry )
	{
		return entry != null && entry.Ident != null && entry.Ident.StartsWith( "group:" );
	}

	public static float TotalWeight( PopulatorLayer layer )
	{
		var total = 0f;
		foreach ( var e in layer.Pool )
			if ( e.Weight > 0 ) total += e.Weight;
		return total;
	}
}
