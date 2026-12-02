package matchpb

import (
	"reflect"
	"testing"

	"google.golang.org/protobuf/proto"
	"google.golang.org/protobuf/reflect/protoreflect"
	"google.golang.org/protobuf/reflect/protoregistry"
)

// Codes d'opération de l'annexe D de docs/spec.md et des ADR 0008 et 0010 : le numéro en
// commentaire de chaque message.
func TestOpCodesMatchAnnexD(t *testing.T) {
	want := map[OpCode]string{
		1: "PlayerState", 2: "RobotSnapshot", 3: "RobotFireIntent", 4: "DamageReport", 5: "ShotClaim",
		6: "RobotDamaged", 7: "KillConfirmed", 8: "ScoreUpdate", 9: "WaveState", 10: "PlacementReport",
		11: "PickupClaim", 12: "PickupGranted", 13: "DownedState", 14: "HostMigration", 15: "ColocSample", 16: "MatchError",
		17: "ServerFrame", 18: "CompactRobotSnapshot", 19: "SquadRoster", 20: "ClientFrame",
	}
	for code, name := range want {
		if _, err := protoregistry.GlobalTypes.FindMessageByName(protoreflect.FullName("unbot.match.v1." + name)); err != nil {
			t.Errorf("message %s absent : %v", name, err)
		}
		if code.String() == "" || OpCode_value[code.String()] != int32(code) {
			t.Errorf("code %d mal nommé : %s", code, code)
		}
	}
	if len(OpCode_name) != len(want)+1 {
		t.Errorf("%d codes d'opération, attendu %d plus OP_CODE_UNSPECIFIED", len(OpCode_name), len(want))
	}
}

// fill donne une valeur non nulle à chaque champ, récursivement.
func fill(m protoreflect.Message) {
	fields := m.Descriptor().Fields()
	for i := 0; i < fields.Len(); i++ {
		f := fields.Get(i)
		switch {
		case f.IsList() && f.Message() != nil:
			item := m.Mutable(f).List().NewElement()
			fill(item.Message())
			m.Mutable(f).List().Append(item)
		case f.IsList():
			m.Mutable(f).List().Append(scalar(f))
		case f.Message() != nil:
			fill(m.Mutable(f).Message())
		default:
			m.Set(f, scalar(f))
		}
	}
}

// scalar rend une valeur non nulle du type d'un champ scalaire.
func scalar(f protoreflect.FieldDescriptor) protoreflect.Value {
	switch f.Kind() {
	case protoreflect.StringKind:
		return protoreflect.ValueOfString("x")
	case protoreflect.BoolKind:
		return protoreflect.ValueOfBool(true)
	case protoreflect.FloatKind:
		return protoreflect.ValueOfFloat32(1.5)
	case protoreflect.DoubleKind:
		return protoreflect.ValueOfFloat64(2.25)
	case protoreflect.EnumKind:
		return protoreflect.ValueOfEnum(1)
	case protoreflect.Uint32Kind:
		return protoreflect.ValueOfUint32(7)
	case protoreflect.Uint64Kind:
		return protoreflect.ValueOfUint64(7)
	case protoreflect.Int32Kind, protoreflect.Sint32Kind:
		return protoreflect.ValueOfInt32(-7)
	case protoreflect.Int64Kind:
		return protoreflect.ValueOfInt64(-7)
	}
	panic("type de champ non prévu : " + f.Kind().String())
}

// Chaque message survit à l'aller-retour binaire, et ses accesseurs répondent, rempli ou nil.
func TestMessagesRoundTrip(t *testing.T) {
	messages := File_match_proto.Messages()
	for i := 0; i < messages.Len(); i++ {
		kind, err := protoregistry.GlobalTypes.FindMessageByName(messages.Get(i).FullName())
		if err != nil {
			t.Fatal(err)
		}
		msg := kind.New()
		fill(msg)
		data, err := proto.Marshal(msg.Interface())
		if err != nil {
			t.Fatal(err)
		}
		back := kind.New().Interface()
		if err := proto.Unmarshal(data, back); err != nil || !proto.Equal(back, msg.Interface()) {
			t.Errorf("%s : aller-retour différent (%v)", messages.Get(i).FullName(), err)
		}
		callAll(t, reflect.ValueOf(back))
		callAll(t, reflect.Zero(reflect.TypeOf(back)))
	}
	enums := File_match_proto.Enums()
	for i := 0; i < enums.Len(); i++ {
		kind, err := protoregistry.GlobalTypes.FindEnumByName(enums.Get(i).FullName())
		if err != nil {
			t.Fatal(err)
		}
		value := reflect.ValueOf(kind.New(1))
		callAll(t, value)
		callAll(t, reflect.New(value.Type()))
	}
}

// callAll appelle chaque méthode sans argument de v (accesseurs, String, Descriptor…).
func callAll(t *testing.T, v reflect.Value) {
	t.Helper()
	for i := 0; i < v.NumMethod(); i++ {
		method := v.Type().Method(i)
		if method.Type.NumIn() == 1 && method.Name != "Reset" {
			v.Method(i).Call(nil)
		}
	}
}
