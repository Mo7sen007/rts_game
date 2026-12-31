shader_type spatial;
render_mode diffuse_burley, specular_schlick_ggx, cull_disabled;

// Terrain material for the Kenney hex tiles.
//
// The Kenney models all share one palette texture (`colormap.png`), sampled
// with the mesh UVs. On top of that this shader:
//  - grades the palette per tile kind with `albedo_tint`,
//  - blends a per-instance supply wash read from MultiMesh custom data
//    (rgb = colour, a = strength), so coverage is painted onto the actual tile
//    surface and follows hills, slopes and the camera,
//  - draws the hovered-hex highlight in world space so it drapes over the tile
//    instead of floating in screen space.
//
// Custom data is only used for the supply wash; terrain layers set
// `use_custom_data` and write (r, g, b, strength) per instance.

uniform sampler2D albedo_texture : source_color, filter_linear, repeat_enable;
uniform vec4 albedo_tint : source_color = vec4(1.0);

uniform vec2 hover_center = vec2(16384.0, 16384.0);
uniform float hover_amount = 0.0;
uniform vec4 hover_color : source_color = vec4(0.98, 0.93, 0.72, 1.0);

varying vec4 v_supply;
varying vec3 v_world;

float hex_distance(vec2 p) {
	float d = -1.0;
	for (int i = 0; i < 6; i++) {
		float a = radians(60.0 * float(i));
		d = max(d, dot(p, vec2(cos(a), sin(a))));
	}
	return d - 0.5;
}

void vertex() {
	v_supply = INSTANCE_CUSTOM;
	v_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

void fragment() {
	vec3 base = texture(albedo_texture, UV).rgb * albedo_tint.rgb;
	float strength = clamp(v_supply.a, 0.0, 1.0);
	vec3 color = mix(base, v_supply.rgb, strength);

	if (hover_amount > 0.001) {
		float d = hex_distance(v_world.xz - hover_center);
		float inside = 1.0 - smoothstep(-0.01, 0.01, d);
		float rim = smoothstep(-0.10, -0.07, d) * (1.0 - smoothstep(-0.045, -0.02, d));
		color = mix(color, hover_color.rgb, (inside * 0.10 + rim * 0.55) * hover_amount);
	}

	ALBEDO = color;
	ROUGHNESS = 0.95;
	SPECULAR = 0.10;
}
