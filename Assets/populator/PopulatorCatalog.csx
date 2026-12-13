//
// Lists what the populator can spawn: sandbox entities and NPCs, mounted games' prefabs and models,
// and props by ident. Also expands pool groups ("group:...") into their members.
//

/// <summary>
/// One spawnable thing, by its sandbox spawn ident.
/// </summary>
public sealed class PopulatorCatalogItem
{
	public string Ident { get; set; }
	public string Title { get; set; }
	public string Kind { get; set; }
}

/// <summary>
/// The parts of a .sent file the catalog reads.
/// </summary>
public sealed class PopulatorSentFile
{
	public string Title { get; set; }
	public string Category { get; set; }
	public string Prefab { get; set; }
	public string RequiredMount { get; set; }
	public bool Developer { get; set; }
}

/// <summary>
/// A place the catalog can list things from.
/// </summary>
public sealed class PopulatorCatalogSource
{
	public string Key { get; set; }
	public string Title { get; set; }
}

public static class PopulatorCatalog
{
	public const string SourceEntities = "entities";
	public const string SourceNpcs = "npcs";
	public const string SourceProp = "prop";
	public const string MountPrefix = "mount:";

	/// <summary>
	/// A mount filter meaning every prefab, whatever its tags.
	/// </summary>
	public const string AnyPrefab = "*";

	/// <summary>
	/// A mount filter meaning the mount's models instead of its prefabs.
	/// </summary>
	public const string Models = "#models";

	public static PopulatorCatalogItem Item( string ident, string title, string kind )
	{
		var item = new PopulatorCatalogItem();
		item.Ident = ident;
		item.Title = title;
		item.Kind = kind;
		return item;
	}

	static PopulatorCatalogSource Source( string key, string title )
	{
		var s = new PopulatorCatalogSource();
		s.Key = key;
		s.Title = title;
		return s;
	}

	/// <summary>
	/// Every source: NPCs, entities, props by name, then each installed mounted game.
	/// </summary>
	public static List<PopulatorCatalogSource> GetSources()
	{
		var list = new List<PopulatorCatalogSource>();
		list.Add( Source( SourceNpcs, "NPCs" ) );
		list.Add( Source( SourceEntities, "Entities" ) );
		list.Add( Source( SourceProp, "Prop by name / looked at" ) );

		foreach ( var mount in Sandbox.Mounting.Directory.GetAll().Where( x => x.Available ).OrderBy( x => x.Title ) )
			list.Add( Source( MountPrefix + mount.Ident, mount.Title ) );

		return list;
	}

	public static bool IsNpcCategory( string category )
	{
		var root = (category ?? "").Split( '/' )[0];
		return root.Equals( "Npc", StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>
	/// Sandbox scripted entities (.sent), either the NPCs or everything else. The scan behind this is
	/// slow (scripts can't use the resource library, so it walks the mounted filesystem), so it runs
	/// once per session and is cached.
	/// </summary>
	public static List<PopulatorCatalogItem> GetEntities( bool npcs, string search )
	{
		if ( Populator.Local.EntityCache == null )
			Populator.Local.EntityCache = ScanEntities( false );

		var list = new List<PopulatorCatalogItem>();
		foreach ( var item in Populator.Local.EntityCache )
		{
			if ( (item.Kind == "NPC") != npcs ) continue;
			if ( Matches( item, search ) ) list.Add( item );
		}

		return list;
	}

	/// <summary>
	/// Folders entities usually live in. Searching only these is fast; searching every mounted folder
	/// takes a few hundred milliseconds, so that only happens when asked for.
	/// </summary>
	static readonly string[] EntityFolders = new string[] { "entities", "entity", "ents", "sents", "npc", "npcs", "weapons", "weapon", "vehicles", "items", "pickups", "props" };

	/// <summary>
	/// Rescans for entities, in every mounted folder when <paramref name="everywhere"/> is set.
	/// </summary>
	public static void RescanEntities( bool everywhere )
	{
		Populator.Local.EntityCache = ScanEntities( everywhere );
		Populator.Local.EntityScanEverywhere = everywhere;
	}

	static List<string> FindEntityFiles( string pattern, bool everywhere )
	{
		var files = new List<string>();

		if ( everywhere )
		{
			files.AddRange( FileSystem.Mounted.FindFile( "/", pattern, true ) );
			return files;
		}

		files.AddRange( FileSystem.Mounted.FindFile( "/", pattern, false ) );

		foreach ( var dir in FileSystem.Mounted.FindDirectory( "/" ) )
		{
			var name = dir.Trim( '/' );
			var wanted = false;
			foreach ( var folder in EntityFolders )
				if ( name.Equals( folder, StringComparison.OrdinalIgnoreCase ) ) wanted = true;

			if ( !wanted ) continue;

			foreach ( var file in FileSystem.Mounted.FindFile( name, pattern, true ) )
				files.Add( name + "/" + file.TrimStart( '/' ) );
		}

		return files;
	}

	static List<PopulatorCatalogItem> ScanEntities( bool everywhere )
	{
		var list = new List<PopulatorCatalogItem>();
		var seen = new HashSet<string>();

		foreach ( var file in FindEntityFiles( "*.sent", everywhere ) )
		{
			var path = file.TrimStart( '/' );
			if ( !seen.Add( path ) ) continue;

			var info = ReadSent( path );
			if ( info == null || info.Developer || string.IsNullOrEmpty( info.Prefab ) ) continue;
			if ( !string.IsNullOrEmpty( info.RequiredMount ) && !IsMountAvailable( info.RequiredMount ) ) continue;

			var npc = IsNpcCategory( info.Category );
			var title = string.IsNullOrWhiteSpace( info.Title ) ? FileName( path ) : info.Title;
			list.Add( Item( "entity:" + path, title, npc ? "NPC" : (info.Category ?? "Entity") ) );
		}

		// Compiled-only entities (from published addons) have no readable source: list them by file name.
		foreach ( var file in FindEntityFiles( "*.sent_c", everywhere ) )
		{
			var path = file.TrimStart( '/' );
			path = path.Substring( 0, path.Length - 2 );
			if ( !seen.Add( path ) ) continue;

			var npc = path.Contains( "/npc", StringComparison.OrdinalIgnoreCase );
			list.Add( Item( "entity:" + path, FileName( path ), npc ? "NPC" : "Entity" ) );
		}

		return list.OrderBy( x => x.Title ).ToList();
	}

	static PopulatorSentFile ReadSent( string path )
	{
		try
		{
			return Json.Deserialize<PopulatorSentFile>( FileSystem.Mounted.ReadAllText( path ) );
		}
		catch
		{
			return null;
		}
	}

	static bool IsMountAvailable( string ident )
	{
		foreach ( var mount in Sandbox.Mounting.Directory.GetAll() )
			if ( mount.Ident == ident ) return mount.Available;
		return false;
	}

	/// <summary>
	/// Mounts the game if needed, then returns it. Null when it isn't installed.
	/// </summary>
	public static async Task<Sandbox.Mounting.BaseGameMount> GetMountAsync( string ident )
	{
		var mount = Sandbox.Mounting.Directory.Get( ident );
		if ( mount == null ) return null;

		if ( !mount.IsMounted )
		{
			mount = await Sandbox.Mounting.Directory.Mount( ident );
			if ( mount == null || !mount.IsMounted ) return null;
		}

		await mount.PrepareAsync();
		return mount;
	}

	/// <summary>
	/// The tags used by a mounted game's prefabs, like npc, item, powerup.
	/// </summary>
	public static async Task<List<string>> GetMountTagsAsync( string ident )
	{
		var mount = await GetMountAsync( ident );
		var tags = new List<string>();
		if ( mount == null ) return tags;

		foreach ( var res in mount.GetAll( Sandbox.Mounting.ResourceType.PrefabFile ) )
		{
			if ( res.Tags == null ) continue;
			foreach ( var t in res.Tags )
				if ( !tags.Contains( t ) ) tags.Add( t );
		}

		tags.Sort();
		return tags;
	}

	/// <summary>
	/// A mounted game's prefabs with a tag (or <see cref="AnyPrefab"/>), or its models (<see cref="Models"/>).
	/// </summary>
	public static async Task<List<PopulatorCatalogItem>> GetMountItemsAsync( string ident, string tag, string search )
	{
		var mount = await GetMountAsync( ident );
		var list = new List<PopulatorCatalogItem>();
		if ( mount == null ) return list;

		if ( tag == Models )
		{
			foreach ( var res in mount.GetAll( Sandbox.Mounting.ResourceType.Model ) )
			{
				if ( res.Flags.HasFlag( Sandbox.Mounting.ResourceFlags.DeveloperOnly ) ) continue;
				var item = Item( "mount:" + res.Path, FileName( res.Path ), "Model" );
				if ( Matches( item, search ) ) list.Add( item );
			}

			return list.OrderBy( x => x.Ident ).ToList();
		}

		var prefabs = new List<Sandbox.Mounting.ResourceLoader>();
		foreach ( var res in mount.GetAll( Sandbox.Mounting.ResourceType.PrefabFile ) )
		{
			var hasTag = tag == AnyPrefab || string.IsNullOrEmpty( tag ) || (res.Tags != null && res.Tags.Contains( tag ));
			if ( hasTag ) prefabs.Add( res );
		}

		// A prefab's real title ("Power-up: Hot rod") is only readable once it's built. That's about a
		// millisecond each, so build them for reasonably sized lists.
		var build = prefabs.Count <= 400;

		foreach ( var res in prefabs )
		{
			if ( build ) MountedPrefabs.Load( res.Path );

			var tags = res.Tags == null ? "" : string.Join( ", ", res.Tags );
			var item = Item( "mountprefab:" + res.Path, PrefabTitle( res.Path ), tags );
			if ( Matches( item, search ) ) list.Add( item );
		}

		return list.OrderBy( x => x.Title ).ToList();
	}

	static string PrefabTitle( string path )
	{
		var title = MountedPrefabs.Title( path );
		if ( !string.IsNullOrWhiteSpace( title ) ) return title;
		return FileName( path );
	}

	public static string FileName( string path )
	{
		var name = System.IO.Path.GetFileName( path ?? "" );
		var dot = name.IndexOf( '.' );
		return dot > 0 ? name.Substring( 0, dot ) : name;
	}

	public static bool Matches( PopulatorCatalogItem item, string search )
	{
		if ( string.IsNullOrWhiteSpace( search ) ) return true;

		foreach ( var word in search.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var inTitle = item.Title != null && item.Title.Contains( word, StringComparison.OrdinalIgnoreCase );
			var inIdent = item.Ident != null && item.Ident.Contains( word, StringComparison.OrdinalIgnoreCase );
			var inKind = item.Kind != null && item.Kind.Contains( word, StringComparison.OrdinalIgnoreCase );
			if ( !inTitle && !inIdent && !inKind ) return false;
		}

		return true;
	}

	/// <summary>
	/// A pool group for a mounted game's prefabs with a tag, narrowed by a search.
	/// </summary>
	public static string MountGroupIdent( string mount, string tag, string search )
	{
		return "group:mount:" + mount + ":" + tag + ":" + (search ?? "");
	}

	/// <summary>
	/// A pool group for sandbox NPCs or entities, narrowed by a search.
	/// </summary>
	public static string EntityGroupIdent( bool npcs, string search )
	{
		return "group:entity:" + (npcs ? "npc" : "other") + ":" + (search ?? "");
	}

	/// <summary>
	/// The spawnables a pool entry stands for: itself, or every member of its group.
	/// </summary>
	public static async Task<List<PopulatorCatalogItem>> ExpandAsync( PopulatorPoolEntry entry )
	{
		var result = new List<PopulatorCatalogItem>();
		if ( entry == null || entry.Ident == null ) return result;

		if ( !PopulatorStore.IsGroup( entry ) )
		{
			result.Add( Item( entry.Ident, entry.Title ?? entry.Ident, Kind( entry.Ident ) ) );
			return result;
		}

		var cache = Populator.Local.GroupCache;
		if ( cache.ContainsKey( entry.Ident ) && cache[entry.Ident].Count > 0 )
			return cache[entry.Ident];

		var parts = entry.Ident.Split( ':', 5 );

		if ( parts.Length >= 4 && parts[1] == "entity" )
		{
			result = GetEntities( parts[2] == "npc", parts[3] );
		}
		else if ( parts.Length >= 4 && parts[1] == "mount" )
		{
			Task<List<PopulatorCatalogItem>> load = GetMountItemsAsync( parts[2], parts[3], parts.Length > 4 ? parts[4] : null );
			result = await load;
		}

		cache[entry.Ident] = result;
		return result;
	}

	/// <summary>
	/// A short label for the kind of thing an ident spawns.
	/// </summary>
	public static string Kind( string ident )
	{
		if ( ident == null ) return "";
		if ( ident.StartsWith( "group:" ) ) return "Group";
		if ( ident.StartsWith( "entity:" ) || ident.StartsWith( "sent:" ) ) return "Entity";
		if ( ident.StartsWith( "mountprefab:" ) ) return "Mount prefab";
		if ( ident.StartsWith( "mount:" ) ) return "Mount model";
		if ( ident.StartsWith( "prop:" ) ) return "Prop";
		if ( ident.StartsWith( "prefab:" ) ) return "Prefab";
		return ident.Split( ':' )[0];
	}

	/// <summary>
	/// Turns what a player typed into a spawn ident: a model path, a mount:// path or a cloud package ident.
	/// </summary>
	public static string IdentFromText( string text )
	{
		text = text == null ? null : text.Trim();
		if ( string.IsNullOrEmpty( text ) ) return null;

		if ( text.StartsWith( "mount://" ) ) return (text.EndsWith( ".prefab" ) ? "mountprefab:" : "mount:") + text;
		if ( text.EndsWith( ".sent" ) ) return "entity:" + text;
		if ( text.Contains( ':' ) && !text.Contains( "://" ) ) return text;
		return "prop:" + text;
	}

	/// <summary>
	/// The prop the local player is looking at, as a spawn ident. Null when there isn't one.
	/// </summary>
	public static PopulatorCatalogItem FromLookedAtProp()
	{
		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() ) return null;

		var eye = player.EyeTransform;
		var from = eye.Position;
		var to = eye.Position + eye.Rotation.Forward * 4096f;
		var tr = player.Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( player.GameObject ).Run();

		if ( !tr.Hit || !tr.GameObject.IsValid() ) return null;

		var prop = tr.GameObject.GetComponentInParent<Prop>( true );
		if ( prop == null || prop.Model == null || prop.Model.IsError ) return null;

		var path = prop.Model.ResourcePath;
		if ( string.IsNullOrEmpty( path ) ) return null;

		var ident = path.StartsWith( "mount://" ) ? "mount:" + path : "prop:" + path;
		return Item( ident, FileName( path ), "Prop" );
	}
}