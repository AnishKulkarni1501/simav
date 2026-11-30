"""Report content. Markup: **bold**, *italic*, `mono`; [@key] citations; {fig:x} {tab:x} {eq:x} cross references."""
import os
CAP = r'C:\Users\Anish Kulkarni\Capstone174'
FIG = os.path.join(CAP, 'docs', 'review2', 'figures')
FIG2 = os.path.join(CAP, 'paper', 'report', 'figures')   # the five diagrams corrected for the report
IMG = os.path.join(os.environ['TEMP'], 'rpt', 'img')
OWN = os.path.join(os.environ['TEMP'], 'rpt', 'charts')
PREV = os.path.join(CAP, 'TestTownPreviews')

META = {
    'title': 'Simulating ML-based Autonomous Vehicles Environment for India',
    'short_title': 'Simulating ML-based Autonomous Vehicles Environment for India',
    'names': ['Anish Kulkarni', 'Anirudh Muraleedharan', 'Mohit Reddy Seekala', 'Anbarasu A.'],
    'srns': ['PES2UG23CS074', 'PES2UG23CS071', 'PES2UG23AM062', 'PES2UG23CS067'],
    'guide': 'Prof. Swathi Priya N',
    'designation': 'Assistant Professor',
    # PES2UG23AM062 is in CSE (AI & ML): name both programmes where the template names the degree.
    'degree_cover_from': 'Computer Science &amp; Engineering<',
    'degree_cover_to': 'Computer Science &amp; Engineering / CSE (AI &amp; ML)<',
    'degree_cert_from': 'in Computer Science and Engineering under rules',
    'degree_cert_to': 'in Computer Science and Engineering / Computer Science and Engineering (AI &amp; ML) under rules',
    'degree_decl_from': '>Computer Science and Engineering<',
    'degree_decl_to': '>Computer Science and Engineering / Computer Science and Engineering (AI &amp; ML)<',
}

ACK = [
    'We would like to express our gratitude to Prof. Swathi Priya N, Assistant Professor, Department of Computer Science and Engineering, PES University, for the continuous guidance, assistance and encouragement throughout the development of this UE23CS441A Capstone Project Phase-3.',
    'We are grateful to the Capstone Project Coordinator, Dr. Vandana M. Ladwani, Associate Professor, Department of Computer Science and Engineering, PES University, for organising, managing and helping with the entire process.',
    'We take this opportunity to thank Dr. Sandesh B J, Chairperson, Department of Computer Science and Engineering, PES University, for all the knowledge and support we have received from the department. We would like to thank Dr. Sridhar K S, Registrar, PES University, for his help.',
    'We are deeply grateful to Late Dr. M. R. Doreswamy, Founder, PES University, whose vision and dedication continue to inspire generations of learners. We would like to express our sincere gratitude to Dr. Nagarjuna Sadineni, Pro Vice-Chancellor, PES University, Dr. Suryaprasad J, Vice-Chancellor, PES University, and Prof. Jawahar Doreswamy, Chancellor, PES University, for providing us various opportunities and enlightenment every step of the way.',
    'Finally, this project could not have been completed without the continual support and encouragement we have received from our parents, family and friends.',
]

ABSTRACT = [
    'Autonomous driving software is built mostly for structured traffic, yet Indian roads mix cars, buses, autorickshaws and two-wheelers with pedestrians, cattle and parked vehicles under weak lane discipline. This project builds a Unity simulator of such conditions and uses it to develop and compare driving agents. We prepared the India Driving Dataset and trained YOLO detectors, built a code-generated Indian town with 56 traffic agents and a perception service, and implemented three decision makers over one shared safety layer: a rule-based autopilot, a large language model tactical planner and a proximal policy optimisation (PPO) policy warm-started by behaviour cloning.',
    'On a seeded benchmark of 300 training-street and 200 held-out scenarios, the hierarchical PPO system matches the autopilot’s completion (64.0% and 54.5%), and a replication on fresh seeds confirms this at a similar collision rate. The PPO policy alone collides far more often, and the LLM planner is safe but slow.',
]

REFS = {
    'carla': 'A. Dosovitskiy, G. Ros, F. Codevilla, A. L\u00f3pez and V. Koltun, \u201cCARLA: An open urban driving simulator,\u201d in *Proc. 1st Annual Conference on Robot Learning (CoRL)*, PMLR vol. 78, pp. 1\u201316, Mountain View, CA, USA, 2017.',
    'idd': 'G. Varma, A. Subramanian, A. Namboodiri, M. Chandraker and C. V. Jawahar, \u201cIDD: A dataset for exploring problems of autonomous navigation in unconstrained environments,\u201d in *Proc. IEEE Winter Conference on Applications of Computer Vision (WACV)*, pp. 1743\u20131751, Waikoloa, HI, USA, 2019, doi: 10.1109/WACV.2019.00190.',
    'yolo': 'J. Redmon, S. Divvala, R. Girshick and A. Farhadi, \u201cYou only look once: Unified, real-time object detection,\u201d in *Proc. IEEE Conference on Computer Vision and Pattern Recognition (CVPR)*, pp. 779\u2013788, Las Vegas, NV, USA, 2016, doi: 10.1109/CVPR.2016.91.',
    'yolov8': 'G. Jocher, A. Chaurasia and J. Qiu, \u201cUltralytics YOLOv8,\u201d software, version 8.0, 2023. [Online]. Available: https://github.com/ultralytics/ultralytics',
    'ppo': 'J. Schulman, F. Wolski, P. Dhariwal, A. Radford and O. Klimov, \u201cProximal policy optimization algorithms,\u201d arXiv preprint arXiv:1707.06347, 2017, doi: 10.48550/arXiv.1707.06347.',
    'gae': 'J. Schulman, P. Moritz, S. Levine, M. Jordan and P. Abbeel, \u201cHigh-dimensional continuous control using generalized advantage estimation,\u201d in *Proc. 4th International Conference on Learning Representations (ICLR)*, San Juan, Puerto Rico, 2016, doi: 10.48550/arXiv.1506.02438.',
    'dqn': 'V. Mnih et al., \u201cHuman-level control through deep reinforcement learning,\u201d *Nature*, vol. 518, no. 7540, pp. 529\u2013533, 2015, doi: 10.1038/nature14236.',
    'kiran': 'B. R. Kiran, I. Sobh, V. Talpaert, P. Mannion, A. A. Al Sallab, S. Yogamani and P. P\u00e9rez, \u201cDeep reinforcement learning for autonomous driving: A survey,\u201d *IEEE Transactions on Intelligent Transportation Systems*, vol. 23, no. 6, pp. 4909\u20134926, 2022, doi: 10.1109/TITS.2021.3054625.',
    'shield': 'M. Alshiekh, R. Bloem, R. Ehlers, B. K\u00f6nighofer, S. Niekum and U. Topcu, \u201cSafe reinforcement learning via shielding,\u201d in *Proc. 32nd AAAI Conference on Artificial Intelligence*, pp. 2669\u20132678, New Orleans, LA, USA, 2018, doi: 10.1609/aaai.v32i1.11797.',
    'drivelikehuman': 'D. Fu, X. Li, L. Wen, M. Dou, P. Cai, B. Shi and Y. Qiao, \u201cDrive like a human: Rethinking autonomous driving with large language models,\u201d in *Proc. IEEE/CVF Winter Conference on Applications of Computer Vision Workshops (WACVW)*, pp. 910\u2013919, Waikoloa, HI, USA, 2024, doi: 10.1109/WACVW60836.2024.00102.',
    'languagempc': 'H. Sha, Y. Mu, Y. Jiang, L. Chen, C. Xu, P. Luo, S. E. Li, M. Tomizuka, W. Zhan and M. Ding, \u201cLanguageMPC: Large language models as decision makers for autonomous driving,\u201d arXiv preprint arXiv:2310.03026, 2023, doi: 10.48550/arXiv.2310.03026.',
    'idm': 'M. Treiber, A. Hennecke and D. Helbing, \u201cCongested traffic states in empirical observations and microscopic simulations,\u201d *Physical Review E*, vol. 62, no. 2, pp. 1805\u20131824, 2000, doi: 10.1103/PhysRevE.62.1805.',
    'purepursuit': 'R. C. Coulter, \u201cImplementation of the pure pursuit path tracking algorithm,\u201d Technical Report CMU-RI-TR-92-01, Robotics Institute, Carnegie Mellon University, Pittsburgh, PA, USA, 1992.',
    'astar': 'P. E. Hart, N. J. Nilsson and B. Raphael, \u201cA formal basis for the heuristic determination of minimum cost paths,\u201d *IEEE Transactions on Systems Science and Cybernetics*, vol. 4, no. 2, pp. 100\u2013107, 1968, doi: 10.1109/TSSC.1968.300136.',
    'rdp': 'D. H. Douglas and T. K. Peucker, \u201cAlgorithms for the reduction of the number of points required to represent a digitized line or its caricature,\u201d *Cartographica*, vol. 10, no. 2, pp. 112\u2013122, 1973, doi: 10.3138/FM57-6770-U75U-7727.',
    'dapg': 'A. Rajeswaran, V. Kumar, A. Gupta, G. Vezzani, J. Schulman, E. Todorov and S. Levine, \u201cLearning complex dexterous manipulation with deep reinforcement learning and demonstrations,\u201d in *Proc. Robotics: Science and Systems (RSS)*, Pittsburgh, PA, USA, 2018, doi: 10.15607/RSS.2018.XIV.049.',
    'airsim': 'S. Shah, D. Dey, C. Lovett and A. Kapoor, \u201cAirSim: High-fidelity visual and physical simulation for autonomous vehicles,\u201d in *Field and Service Robotics*, Springer Proceedings in Advanced Robotics, vol. 5, pp. 621\u2013635, 2018, doi: 10.1007/978-3-319-67361-5_40.',
    'sumo': 'P. A. Lopez et al., \u201cMicroscopic traffic simulation using SUMO,\u201d in *Proc. 21st International Conference on Intelligent Transportation Systems (ITSC)*, pp. 2575\u20132582, Maui, HI, USA, 2018, doi: 10.1109/ITSC.2018.8569938.',
    'mlagents': 'A. Juliani et al., \u201cUnity: A general platform for intelligent agents,\u201d arXiv preprint arXiv:1809.02627, 2018, doi: 10.48550/arXiv.1809.02627.',
    'kitti': 'A. Geiger, P. Lenz and R. Urtasun, \u201cAre we ready for autonomous driving? The KITTI vision benchmark suite,\u201d in *Proc. IEEE Conference on Computer Vision and Pattern Recognition (CVPR)*, pp. 3354\u20133361, Providence, RI, USA, 2012, doi: 10.1109/CVPR.2012.6248074.',
    'coco': 'T.-Y. Lin et al., \u201cMicrosoft COCO: Common objects in context,\u201d in *Proc. European Conference on Computer Vision (ECCV)*, pp. 740\u2013755, Zurich, Switzerland, 2014, doi: 10.1007/978-3-319-10602-1_48.',
    'nuscenes': 'H. Caesar et al., \u201cnuScenes: A multimodal dataset for autonomous driving,\u201d in *Proc. IEEE/CVF Conference on Computer Vision and Pattern Recognition (CVPR)*, pp. 11621\u201311631, Seattle, WA, USA, 2020, doi: 10.1109/CVPR42600.2020.01164.',
    'mcnemar': 'Q. McNemar, \u201cNote on the sampling error of the difference between correlated proportions or percentages,\u201d *Psychometrika*, vol. 12, no. 2, pp. 153\u2013157, 1947, doi: 10.1007/BF02295996.',
    'endtoend': 'M. Bojarski et al., \u201cEnd to end learning for self-driving cars,\u201d arXiv preprint arXiv:1604.07316, 2016, doi: 10.48550/arXiv.1604.07316.',
}

from ch1_3 import DOC as D1
from ch4_5 import DOC as D2
from ch6_7 import DOC as D3
from ch8_end import DOC as D4
DOC = D1 + D2 + D3 + D4
