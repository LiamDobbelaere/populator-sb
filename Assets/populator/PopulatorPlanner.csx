//
// Works out where everything goes before anything spawns. The preview draws this plan and Populate
// spawns exactly it, so what you see is what you get.
//

/// <summary>
/// One thing to spawn, and where.
/// </summary>
public sealed class PlannedSpawn
{
	public string Ident { get; set; }
	public string Title { get; set; }
	public Vector3 Position { get; set; }
	public float Yaw { get; set; }
	public int Layer { get; set; }
}

/// <summary>
/// How one layer of a plan turned out.
/// </summary>
public sealed class PlannedLayer
{
	public string Name { get; set; }
	public Color Color { get; set; }
	public int Target { get; set; }
	public int Placed { get; set; }
	public bool Freeze { get; set; }

	/// <summary>Lower spawns onto the floor if they end up hovering (the layer has no height offset).</summary>
	public bool Settle { get; set; }
	public string Problem { get; set; }

	/// <summary>Where this layer samples: a box, or a circle around <see cref="Center"/>.</summary>
	public BBox Area { get; set; }
	public bool Circular { get; set; }
	public Vector3 Center { get; set; }
	public float Radius { get; set; }

	/// <summary>True when the layer has its own area instead of the preset's.</summary>
	public bool OwnArea { get; set; }
}

/// <summary>
/// A finished plan for one preset on one map.
/// </summary>
public sealed class PopulatePlan
{
	/// <summary>
	/// The scene it was made for, by id, so a kept plan doesn't keep a finished scene alive.
	/// </summary>
	public Guid SceneId { get; set; }
	public string PresetName { get; set; }
	public BBox Area { get; set; }
	public bool Circular { get; set; }
	public Vector3 Center { get; set; }
	public float Radius { get; set; }
	public int ConfigHash { get; set; }
	public bool UsedNavMesh { get; set; }
	public bool BuiltNavMesh { get; set; }
	public List<PlannedSpawn> Spawns { get; set; } = new List<PlannedSpawn>();
	public List<PlannedLayer> Layers { get; set; } = new List<PlannedLayer>();
}

/// <summary>
/// One pickable thing with its share of the layer's weight.
/// </summary>
public sealed class PopulatorChoice
{
	public PopulatorCatalogItem Item { get; set; }
	public float Weight { get; set; }
}

/// <summary>
/// Points bucketed into cells, for quick "is anything within r" checks.
/// </summary>
public sealed class PopulatorSpacingGrid
{
	public float Cell { get; set; } = 256f;
	public Dictionary<long, List<Vector3>> Cells { get; set; } = new Dictionary<long, List<Vector3>>();

	static long Key( int x, int y, int z )
	{
		return ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);
	}

	int Coord( float v ) => (int)MathF.Floor( v / Cell );

	public void Add( Vector3 p )
	{
		var k = Key( Coord( p.x ), Coord( p.y ), Coord( p.z ) );
		if ( !Cells.ContainsKey( k ) ) Cells[k] = new List<Vector3>();
		Cells[k].Add( p );
	}

	public bool AnyWithin( Vector3 p, float r )
	{
		if ( r <= 0 || Cells.Count == 0 ) return false;

		var reach = (int)MathF.Ceiling( r / Cell );
		var cx = Coord( p.x );
		var cy = Coord( p.y );
		var cz = Coord( p.z );
		var r2 = r * r;

		for ( int dx = -reach; dx <= reach; dx++ )
		{
			for ( int dy = -reach; dy <= reach; dy++ )
			{
				for ( int dz = -reach; dz <= reach; dz++ )
				{
					List<Vector3> list;
					if ( !Cells.TryGetValue( Key( cx + dx, cy + dy, cz + dz ), out list ) ) continue;

					foreach ( var q in list )
						if ( (q - p).LengthSquared < r2 ) return true;
				}
			}
		}

		return false;
	}
}

/// <summary>
/// One layer's working state while it's planned.
/// </summary>
public sealed class PopulatorLayerJob
{
	public PopulatorLayer Layer { get; set; }
	public PlannedLayer Stats { get; set; }
	public int Index { get; set; }
	public List<PopulatorChoice> Choices { get; set; } = new List<PopulatorChoice>();
	public float TotalWeight { get; set; }
	public int Target { get; set; }
	public int Attempts { get; set; }
	public bool UseNavMesh { get; set; }
	public bool TopOnly { get; set; }
	public float MinSlopeZ { get; set; }
	public PopulatorSpacingGrid Points { get; set; }
}

/// <summary>
/// A plan being made, a slice per frame so big maps don't hitch.
/// </summary>
public sealed class PopulatorPlanJob
{
	public Scene Scene { get; set; }
	public PopulatorPreset Preset { get; set; }
	public PopulatePlan Plan { get; set; }
	public Random Rng { get; set; }
	public Task PrepareTask { get; set; }
	public List<PopulatorLayerJob> Layers { get; set; } = new List<PopulatorLayerJob>();
	public PopulatorSpacingGrid AllPoints { get; set; }
	public List<SceneTraceResult> Floors { get; set; } = new List<SceneTraceResult>();
	public float Top { get; set; }
	public float Bottom { get; set; }

	/// <summary>Anything this high is the map's lid (a sealed sky or ceiling), not a floor.</summary>
	public float Lid { get; set; }

	/// <summary>The heights people actually play at, from the map's spawn points: floors far outside are pits or the void.</summary>
	public float MinZ { get; set; }
	public float MaxZ { get; set; }

	/// <summary>Share of the area that has floor at all. Sparse maps get more attempts.</summary>
	public float FloorRate { get; set; } = 1f;
	public bool Ready { get; set; }
	public bool Done { get; set; }
	public bool Populate { get; set; }
	public BBox WorldBounds { get; set; }
	public Vector3 Origin { get; set; }
	public string Status { get; set; }
	public int LayerIndex { get; set; }
	public int Attempt { get; set; }
}

/// <summary>
/// Picks spawn points for a preset: random spots on the map's floors, with spacing, slope and clearance rules.
/// </summary>
public static class PopulatorPlanner
{
	/// <summary>
	/// The most a single plan places, across all layers.
	/// </summary>
	public const int MaxSpawns = 5000;

	const float Headroom = 56f;

	// Clip brushes are invisible walls and lids, not floors: traces go through them to the real floor.
	static readonly string[] IgnoreTags = new string[] { "trigger", "player", "npc", "ragdoll", "debris", "water", "skybox", "sky", "playerclip", "npcclip", "clip" };

	static BBox ClearanceHull()
	{
		return new BBox( new Vector3( -12, -12, 0 ), new Vector3( 12, 12, 64 ) );
	}

	/// <summary>
	/// A stable hash of everything that changes a plan.
	/// </summary>
	public static int HashConfig( PopulatorPreset preset )
	{
		return Json.Serialize( preset ).GetHashCode();
	}

	/// <summary>
	/// True when the scene has a navmesh with something in it (enabled isn't enough: it may never have been built).
	/// </summary>
	public static bool HasNavMesh( Sandbox.Navigation.NavMesh navmesh )
	{
		return navmesh != null && navmesh.IsEnabled && !navmesh.IsGenerating && navmesh.GetRandomPoint().HasValue;
	}

	/// <summary>
	/// The map''s bounds: loaded map instances, or else everything static in the physics world.
	/// Returns false when there's nothing to go by.
	/// </summary>
	public static bool TryGetWorldBounds( Scene scene, out BBox bounds )
	{
		bounds = default;
		var found = false;

		foreach ( var map in scene.GetAllComponents<MapInstance>() )
		{
			var b = map.Bounds;
			if ( b.Size.Length < 1f ) continue;
			bounds = found ? bounds.AddBBox( b ) : b;
			found = true;
		}

		if ( found ) return true;

		// Static physics bodies give the true extent, terrain included (some maps report empty bounds).
		foreach ( var body in scene.PhysicsWorld.Bodies )
		{
			if ( body == null || body.BodyType.ToString() != "Static" ) continue;
			var b = body.GetBounds();
			if ( b.Size.Length < 1f || b.Size.Length > 1000000f ) continue;
			bounds = found ? bounds.AddBBox( b ) : b;
			found = true;
		}

		if ( found ) return true;

		// Last resort: everything with static collision.
		foreach ( var collider in scene.GetAllComponents<Collider>() )
		{
			if ( collider == null || collider.IsTrigger ) continue;
			if ( collider.GameObject.Components.Get<Rigidbody>() != null ) continue;
			var b = collider.GameObject.GetBounds();
			if ( b.Size.Length < 1f || b.Size.Length > 1000000f ) continue;
			bounds = found ? bounds.AddBBox( b ) : b;
			found = true;
		}

		return found;
	}

	/// <summary>
	/// Starts planning a preset. Call <see cref="Step"/> every frame until it returns true.
	/// <paramref name="origin"/> is the centre for <see cref="PopulateArea.AroundMe"/>.
	/// </summary>
	public static PopulatorPlanJob Start( Scene scene, PopulatorPreset preset, Vector3 origin )
	{
		var job = new PopulatorPlanJob();
		job.Scene = scene;
		job.Preset = preset;
		job.Rng = new Random( preset.Seed );

		var plan = new PopulatePlan();
		plan.SceneId = scene.Id;
		plan.PresetName = preset.Name;
		plan.ConfigHash = HashConfig( preset );
		job.Plan = plan;

		BBox worldBounds;
		if ( !TryGetWorldBounds( scene, out worldBounds ) )
		{
			var problem = new PlannedLayer();
			problem.Name = "Map";
			problem.Problem = "Couldn't find the map's bounds.";
			plan.Layers.Add( problem );
			job.Ready = true;
			job.Done = true;
			return job;
		}

		job.WorldBounds = worldBounds;
		job.Origin = origin;
		job.Top = worldBounds.Maxs.z + 8f;
		job.Lid = worldBounds.Maxs.z - 40f;

		// Keep to the heights around the map's player spawns, when it has some.
		job.MinZ = float.MinValue;
		job.MaxZ = float.MaxValue;
		var spawnHeights = scene.GetAllComponents<SpawnPoint>().Select( sp => sp.WorldPosition.z ).ToList();
		if ( spawnHeights.Count > 0 )
		{
			job.MinZ = spawnHeights.Min() - 1024f;
			job.MaxZ = spawnHeights.Max() + 4096f;
		}
		job.Bottom = worldBounds.Mins.z - 8f;

		if ( preset.Area == PopulateArea.AroundMe )
		{
			var r = MathF.Max( 64f, preset.Radius );
			plan.Area = new BBox( new Vector3( origin.x - r, origin.y - r, job.Bottom ), new Vector3( origin.x + r, origin.y + r, job.Top ) );
			plan.Circular = true;
			plan.Center = origin;
			plan.Radius = r;
		}
		else
		{
			plan.Area = worldBounds;
		}

		job.AllPoints = new PopulatorSpacingGrid();
		job.AllPoints.Cell = MathF.Max( 64f, preset.LayerSeparation );

		// How much of the area has floor at all? A few rooftops in a huge skybox need far more tries per placement.
		var probe = new Random( preset.Seed + 7919 );
		var probeFloors = new List<SceneTraceResult>();
		var withFloor = 0;
		for ( int i = 0; i < 160; i++ )
		{
			var px = plan.Area.Mins.x + probe.NextSingle() * plan.Area.Size.x;
			var py = plan.Area.Mins.y + probe.NextSingle() * plan.Area.Size.y;
			probeFloors.Clear();
			FindFloors( job, px, py, false, probeFloors );
			if ( probeFloors.Count > 0 ) withFloor++;
		}
		job.FloorRate = Math.Max( 0.03f, withFloor / 160f );

		job.PrepareTask = PrepareAsync( job );
		return job;
	}

	/// <summary>
	/// Resolves every layer's pool (mounting games if needed) and works out how many to place.
	/// </summary>
	static async Task PrepareAsync( PopulatorPlanJob job )
	{
		var preset = job.Preset;
		var plan = job.Plan;


		var navmesh = job.Scene.NavMesh;
		var navmeshReady = HasNavMesh( navmesh );

		// A "NavMesh only" layer on a map that has none: build one, once. It stays for the rest of
		// the session, so later plans (and the sandbox's NPCs) use it too.
		var wantsNavMesh = false;
		for ( int li = 0; li < preset.Layers.Count; li++ )
			if ( preset.Layers[li].Enabled && preset.Layers[li].Placement == PopulatePlacement.NavMesh ) wantsNavMesh = true;

		if ( wantsNavMesh && !navmeshReady && navmesh != null && !navmesh.IsGenerating )
		{
			job.Status = "Building a navmesh for this map (only the first time)…";
			navmesh.IsEnabled = true;

			// Left to itself it only covers what the engine guesses the play area is; cover the whole map,
			// unless the map's author picked the bounds.
			if ( !navmesh.CustomBounds )
			{
				var b = job.WorldBounds;
				navmesh.CustomBounds = true;
				navmesh.Bounds = new BBox( b.Mins - new Vector3( 64f, 64f, 64f ), b.Maxs + new Vector3( 64f, 64f, 256f ) );
			}

			Task<bool> build = navmesh.Generate( job.Scene.PhysicsWorld );
			var built = await build;
			navmeshReady = built && HasNavMesh( navmesh );
			plan.BuiltNavMesh = navmeshReady;
			job.Status = null;
		}

		for ( int li = 0; li < preset.Layers.Count; li++ )
		{
			var layer = preset.Layers[li];

			var stats = new PlannedLayer();
			stats.Name = layer.Name;
			stats.Color = layer.Color;
			stats.Freeze = layer.Freeze;
			stats.Settle = layer.HeightOffset <= 0.5f;
			plan.Layers.Add( stats );

			// The layer's own area, or the preset's.
			if ( layer.Area == PopulateLayerArea.AroundMe )
			{
				var r = MathF.Max( 64f, layer.Radius );
				var o = job.Origin;
				stats.Area = new BBox( new Vector3( o.x - r, o.y - r, job.Bottom ), new Vector3( o.x + r, o.y + r, job.Top ) );
				stats.Circular = true;
				stats.Center = o;
				stats.Radius = r;
				stats.OwnArea = true;
			}
			else if ( layer.Area == PopulateLayerArea.WholeMap )
			{
				stats.Area = job.WorldBounds;
				stats.OwnArea = !(preset.Area == PopulateArea.WholeMap);
			}
			else
			{
				stats.Area = plan.Area;
				stats.Circular = plan.Circular;
				stats.Center = plan.Center;
				stats.Radius = plan.Radius;
			}

			var areaXY = stats.Circular ? MathF.PI * stats.Radius * stats.Radius : stats.Area.Size.x * stats.Area.Size.y;

			var lj = new PopulatorLayerJob();
			lj.Layer = layer;
			lj.Stats = stats;
			lj.Index = li;
			job.Layers.Add( lj );

			if ( !layer.Enabled )
			{
				stats.Problem = "Disabled.";
				continue;
			}

			// Flatten the pool: a group shares its weight between its members.
			for ( int pi = 0; pi < layer.Pool.Count; pi++ )
			{
				var entry = layer.Pool[pi];
				if ( entry.Weight <= 0 ) continue;

				Task<List<PopulatorCatalogItem>> expand = PopulatorCatalog.ExpandAsync( entry );
				var members = await expand;
				if ( members.Count == 0 ) continue;

				for ( int mi = 0; mi < members.Count; mi++ )
				{
					var choice = new PopulatorChoice();
					choice.Item = members[mi];
					choice.Weight = entry.Weight / members.Count;
					lj.Choices.Add( choice );
					lj.TotalWeight += choice.Weight;
				}
			}

			if ( lj.Choices.Count == 0 )
			{
				stats.Problem = layer.Pool.Count == 0 ? "The pool is empty." : "Nothing in the pool could be found (is the game installed?).";
				continue;
			}

			// Fixed count: try until we have enough. Density: every attempt is one sample of the floor.
			if ( layer.Mode == PopulateAmountMode.Count )
			{
				lj.Target = Math.Max( 0, layer.Count );
				lj.Attempts = (int)Math.Min( 40000f, (lj.Target * 40 + 200) / job.FloorRate );
				stats.Target = lj.Target;
			}
			else
			{
				lj.Attempts = Math.Min( (int)MathF.Round( layer.Density * areaXY / 1000000f ), 60000 );
				lj.Target = layer.MaxCount > 0 ? layer.MaxCount : int.MaxValue;
			}

			lj.UseNavMesh = layer.Placement == PopulatePlacement.NavMesh || (layer.Placement == PopulatePlacement.Auto && navmeshReady);
			if ( layer.Placement == PopulatePlacement.NavMesh && !navmeshReady )
			{
				stats.Problem = navmesh != null && navmesh.IsGenerating ? "The navmesh is still being built. Press Preview again in a moment." : "Couldn't build a navmesh for this map, so nothing could be placed. Try Any floor.";
				lj.Attempts = 0;
				continue;
			}

			if ( lj.UseNavMesh ) plan.UsedNavMesh = true;

			lj.Points = new PopulatorSpacingGrid();
			lj.Points.Cell = MathF.Max( 64f, layer.MinSpacing );
			lj.MinSlopeZ = MathF.Cos( Math.Clamp( layer.MaxSlope, 0f, 89.9f ) * MathF.PI / 180f );
			lj.TopOnly = layer.Placement == PopulatePlacement.TopSurface;
		}

		job.Ready = true;
	}

	/// <summary>
	/// Does up to <paramref name="budget"/> traces of work. Returns true when the plan is finished.
	/// </summary>
	public static bool Step( PopulatorPlanJob job, int budget )
	{
		if ( job.Done ) return true;
		if ( !job.Ready || !job.Scene.IsValid() ) return false;

		var plan = job.Plan;
		var preset = job.Preset;
		var rng = job.Rng;
		var navmesh = job.Scene.NavMesh;
		var traces = 0;

		while ( job.LayerIndex < job.Layers.Count )
		{
			var lj = job.Layers[job.LayerIndex];
			var layer = lj.Layer;
			var stats = lj.Stats;

			while ( job.Attempt < lj.Attempts )
			{
				if ( stats.Placed >= lj.Target || plan.Spawns.Count >= MaxSpawns ) break;
				if ( traces >= budget ) return false;

				job.Attempt++;

				// Random column in the area.
				float x;
				float y;
				if ( stats.Circular )
				{
					var ang = rng.NextSingle() * MathF.PI * 2f;
					var dist = MathF.Sqrt( rng.NextSingle() ) * stats.Radius;
					x = stats.Center.x + MathF.Cos( ang ) * dist;
					y = stats.Center.y + MathF.Sin( ang ) * dist;
				}
				else
				{
					var box = stats.Area;
					x = box.Mins.x + rng.NextSingle() * box.Size.x;
					y = box.Mins.y + rng.NextSingle() * box.Size.y;
				}

				// Draw every random number up front, so a rejected spot doesn't reshuffle the rest.
				var pickFloor = rng.NextSingle();
				var yaw = layer.RandomYaw ? rng.NextSingle() * 360f : 0f;
				var pick = rng.NextSingle() * lj.TotalWeight;

				var floors = job.Floors;
				floors.Clear();
				traces += FindFloors( job, x, y, lj.TopOnly, floors );

				if ( floors.Count == 0 ) continue;

				var floor = floors[Math.Min( (int)(pickFloor * floors.Count), floors.Count - 1 )];
				if ( floor.Normal.z < lj.MinSlopeZ ) continue;

				var pos = floor.HitPosition;

				if ( lj.UseNavMesh )
				{
					var snapped = navmesh.GetClosestPoint( pos, 48f );
					if ( !snapped.HasValue ) continue;
					if ( MathF.Abs( snapped.Value.z - pos.z ) > 40f ) continue;
					pos = snapped.Value;
				}

				if ( lj.Points.AnyWithin( pos, layer.MinSpacing ) ) continue;
				if ( preset.LayerSeparation > 0 && job.AllPoints.AnyWithin( pos, preset.LayerSeparation ) ) continue;
				if ( layer.AvoidOccupied && !SpawnPlacement.IsPositionClear( pos + Vector3.Up * 4f, ClearanceHull(), null ) ) continue;

				var item = Pick( lj.Choices, pick );

				var spawn = new PlannedSpawn();
				spawn.Ident = item.Ident;
				spawn.Title = item.Title;
				spawn.Position = pos + Vector3.Up * layer.HeightOffset;
				spawn.Yaw = yaw;
				spawn.Layer = lj.Index;
				plan.Spawns.Add( spawn );

				lj.Points.Add( pos );
				job.AllPoints.Add( pos );
				stats.Placed++;
			}

			if ( layer.Enabled && layer.Mode == PopulateAmountMode.Count && lj.Attempts > 0 && stats.Placed < lj.Target && stats.Problem == null )
				stats.Problem = $"Only room for {stats.Placed} of {lj.Target}. Lower the spacing, raise the slope limit or widen the area.";

			if ( plan.Spawns.Count >= MaxSpawns && stats.Problem == null )
				stats.Problem = $"Stopped at the {MaxSpawns} limit.";

			job.LayerIndex++;
			job.Attempt = 0;
		}

		job.Done = true;
		return true;
	}

	static PopulatorCatalogItem Pick( List<PopulatorChoice> choices, float pick )
	{
		foreach ( var c in choices )
		{
			pick -= c.Weight;
			if ( pick <= 0 ) return c.Item;
		}

		return choices[choices.Count - 1].Item;
	}

	/// <summary>
	/// Traces down a column and collects the floors in it that have room to stand on. Returns the number of traces.
	/// </summary>
	static int FindFloors( PopulatorPlanJob job, float x, float y, bool topOnly, List<SceneTraceResult> floors )
	{
		var scene = job.Scene;
		var bottom = job.Bottom;
		var z = job.Top;
		var traces = 0;

		for ( int i = 0; i < 16; i++ )
		{
			if ( z <= bottom ) break;

			var from = new Vector3( x, y, z );
			var to = new Vector3( x, y, bottom );
			var tr = scene.Trace.Ray( from, to ).IgnoreDynamic().WithoutTags( IgnoreTags ).Run();
			traces++;

			if ( !tr.Hit ) break;

			// Started inside a wall or floor: step down through it.
			if ( tr.StartedSolid || tr.Distance < 0.05f )
			{
				z -= 16f;
				continue;
			}

			var hit = tr.HitPosition;

			// The lid over a sealed map: look under it, and don't count it as the top surface.
			if ( hit.z > job.Lid )
			{
				z = hit.z - 8f;
				continue;
			}

			// Everything from here down is below where anyone plays (a death pit, the void).
			if ( hit.z < job.MinZ ) break;

			if ( tr.Normal.z > 0.1f && !IsSky( tr ) && hit.z <= job.MaxZ )
			{
				// A floor right under a ceiling isn't somewhere to stand.
				var upFrom = hit + Vector3.Up * 2f;
				var upTo = hit + Vector3.Up * Headroom;
				var up = scene.Trace.Ray( upFrom, upTo ).IgnoreDynamic().WithoutTags( IgnoreTags ).Run();
				traces++;

				if ( !up.Hit ) floors.Add( tr );
			}

			if ( topOnly ) break;
			z = hit.z - 8f;
		}

		return traces;
	}

	static bool IsSky( SceneTraceResult tr )
	{
		if ( tr.Surface == null ) return false;
		var name = tr.Surface.ResourceName;
		return name != null && name.Contains( "sky", StringComparison.OrdinalIgnoreCase );
	}
}
