A small made-up TIA Portal VCI export for the offline tools. Every name is
made up. The blocks are the V20 exports in ../SimaticML and ../Synthetic under new names (Conveyor_Ctrl, Belt_Calc,
Line_Data, Lift_Sequence, Motor_Data; F_Guard is ZZ_Test_FBD with its language set to F_FBD). The instance DBs, the tag
table, the SCL file, the safety OB FOB_RTG1 and its F-DB F_Guard_Data, the two .liblink files and the two .vci files are
written by hand after the layout in
docs/OFFLINE-MODE.md; the .vci files' contents are an imitation until checked against a real export (*Offline 5*).

Stl/Lamp_Logic.xml is a made-up STL block (two networks) written by hand; the GRAPH/STL compare test copies it into both
sides of a compare.
Fbd/Door_Logic.xml is a made-up FBD block (an AND into an OR into an assignment; a TON) written by hand for the
FBD-changes-in-words test.
Fbd/F_Stop.xml is a made-up F_FBD block (ESTOP1, ACK_GL, TWO_HAND) written by hand for the safety-boxes-in-words test.
